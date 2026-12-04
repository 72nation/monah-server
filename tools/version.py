"""Monah Server versioning: MAJOR.FEATURES.FIXES, driven by Conventional Commits.

The version lives in src/MonahServer/MonahServer.csproj (<Version>, plus AssemblyVersion, FileVersion and
InformationalVersion, which must agree). Releases are tagged v<version>. Every release has a docs/CHANGELOG.md entry.

How commits since the last tag decide the next version:
  MAJOR    a "!" after the type (feat!: ..., fix(api)!: ...) or a "BREAKING CHANGE:" footer
  FEATURES feat: ...                      (new features)
  FIXES    fix: / perf: / security: / revert: ...  (bug fixes)
  none     docs, chore, ci, build, test, style, refactor: no release

Commands (run from anywhere in the repo):
  python tools/version.py current               print the csproj version
  python tools/version.py plan [--bump B]       JSON plan: last tag, bump, next version, release yes/no, notes
  python tools/version.py apply X.Y.Z           write X.Y.Z into the csproj, installer and docs, add a CHANGELOG entry
  python tools/version.py sync-docs             rewrite the release blocks in README.md and docs/ for the csproj version
  python tools/version.py notes X.Y.Z           print the CHANGELOG section of X.Y.Z (release body)
  python tools/version.py check                 validate format and consistency (CI and the pre-push hook)
  python tools/version.py lint-msg FILE|-       validate one commit message (commit-msg hook)
"""
import datetime
import json
import os
import re
import subprocess
import sys

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), '..'))
CSPROJ = os.path.join(ROOT, 'src', 'MonahServer', 'MonahServer.csproj')
ISS = os.path.join(ROOT, 'installer', 'MonahServer.iss')
CHANGELOG = os.path.join(ROOT, 'docs', 'CHANGELOG.md')
# Files with a generated "latest release" block between these markers (kept in step by apply and verified by check)
RELEASE_DOCS = [os.path.join(ROOT, 'README.md'), os.path.join(ROOT, 'docs', 'USER-GUIDE.md')]
BLOCK = re.compile(r'(<!-- release:start -->\r?\n).*?(\r?\n<!-- release:end -->)', re.S)
SEMVER = re.compile(r'^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$')
TYPES = ('feat', 'fix', 'perf', 'security', 'revert', 'docs', 'chore', 'ci', 'build', 'test', 'style', 'refactor')
HEADER = re.compile(r'^(?P<type>[a-z]+)(?:\((?P<scope>[^)]+)\))?(?P<bang>!)?: (?P<subject>\S.*)$')
REPO_URL = 'https://github.com/' + os.environ.get('GITHUB_REPOSITORY', '72nation/monah-server')


def read(path):
    with open(path, encoding='utf-8-sig') as f:
        return f.read()


def write(path, text, bom=False):
    with open(path, 'w', encoding='utf-8-sig' if bom else 'utf-8', newline='') as f:
        f.write(text)


def has_bom(path):
    with open(path, 'rb') as f:
        return f.read(3) == b'\xef\xbb\xbf'


def git(*args):
    return subprocess.run(['git', *args], cwd=ROOT, capture_output=True, text=True, encoding='utf-8').stdout.strip()


def parse(v):
    m = SEMVER.match(v or '')
    if not m:
        raise SystemExit(f'"{v}" is not MAJOR.FEATURES.FIXES (for example 1.4.2)')
    return tuple(int(x) for x in m.groups())


def fmt(t):
    return '.'.join(str(x) for x in t)


def csproj_fields():
    text = read(CSPROJ)
    out = {}
    for tag in ('Version', 'AssemblyVersion', 'FileVersion', 'InformationalVersion'):
        m = re.search(rf'<{tag}>([^<]*)</{tag}>', text)
        out[tag] = m.group(1).strip() if m else None
    return out


def current():
    return csproj_fields()['Version']


def last_tag():
    tags = [t for t in git('tag', '--list', 'v*', '--merged', 'HEAD').splitlines() if SEMVER.match(t[1:])]
    return max(tags, key=lambda t: parse(t[1:])) if tags else None


def commits_since(tag):
    rng = f'{tag}..HEAD' if tag else 'HEAD'
    raw = git('log', rng, '--no-merges', '--format=%H%x1f%B%x1e')
    out = []
    for rec in raw.split('\x1e'):
        rec = rec.strip()
        if not rec:
            continue
        sha, _, body = rec.partition('\x1f')
        lines = body.strip().splitlines()
        out.append((sha.strip(), lines[0] if lines else '', '\n'.join(lines[1:])))
    return out


def classify(header, body):
    m = HEADER.match(header)
    if not m:
        return None, header
    if header.startswith('chore(release)'):
        return None, header
    kind = m['type']
    if m['bang'] or re.search(r'^BREAKING[ -]CHANGE:', body, re.M):
        return 'major', m['subject']
    if kind == 'feat':
        return 'minor', m['subject']
    if kind in ('fix', 'perf', 'security', 'revert'):
        return 'patch', m['subject']
    return None, m['subject']


def bump(v, level):
    a, b, c = parse(v)
    return fmt((a + 1, 0, 0) if level == 'major' else (a, b + 1, 0) if level == 'minor' else (a, b, c + 1))


def plan(force=None):
    cur = current()
    tag = last_tag()
    groups = {'major': [], 'minor': [], 'patch': []}
    for sha, header, body in commits_since(tag):
        level, subject = classify(header, body)
        if level:
            groups[level].append((sha, subject))
    level = 'major' if groups['major'] else 'minor' if groups['minor'] else 'patch' if groups['patch'] else None
    if force and force != 'auto':
        level = force
    if tag is None:
        # First release: publish the version already in the csproj.
        nxt, release, level = cur, True, level or 'initial'
    else:
        base = tag[1:]
        if parse(cur) > parse(base):
            nxt, release = cur, True          # bumped by hand on the dev PC: honour it
        elif level:
            nxt, release = bump(base, level), True
        else:
            nxt, release = base, False
    return {'current': cur, 'last_tag': tag, 'bump': level, 'next': nxt, 'release': release,
            'notes': notes_from(groups), 'counts': {k: len(v) for k, v in groups.items()}}


def notes_from(groups):
    parts = []
    for key, title in (('major', 'Breaking changes'), ('minor', 'Features'), ('patch', 'Fixes')):
        if groups[key]:
            parts.append(f'### {title}')
            parts += [f'- {s[0].upper() + s[1:]} ([{sha[:7]}]({REPO_URL}/commit/{sha}))' for sha, s in groups[key]]
            parts.append('')
    return '\n'.join(parts).strip()


def apply(version, notes=''):
    parse(version)
    bom = has_bom(CSPROJ)
    text = read(CSPROJ)
    for tag, val in (('Version', version), ('AssemblyVersion', version + '.0'), ('FileVersion', version + '.0'),
                     ('InformationalVersion', version)):
        text, n = re.subn(rf'<{tag}>[^<]*</{tag}>', f'<{tag}>{val}</{tag}>', text)
        if n != 1:
            raise SystemExit(f'{tag} not found exactly once in the csproj')
    write(CSPROJ, text, bom)
    bom = has_bom(ISS)
    iss = read(ISS)
    iss = re.sub(r'(#define AppVersion ")[^"]*(")', rf'\g<1>{version}\g<2>', iss, count=1)
    write(ISS, iss, bom)
    log = read(CHANGELOG)
    if not re.search(rf'^## {re.escape(version)}\b', log, re.M):
        today = datetime.date.today().isoformat()
        entry = f'## {version} ({today})\n\n{notes.strip() or "Maintenance release."}\n\n'
        m = re.search(r'^## ', log, re.M)
        log = log[:m.start()] + entry + log[m.start():] if m else log.rstrip() + '\n\n' + entry
        write(CHANGELOG, log, has_bom(CHANGELOG))
    sync_docs(version)


def release_date(version):
    m = re.search(rf'^## {re.escape(version)} \((\d{{4}}-\d{{2}}-\d{{2}})\)', read(CHANGELOG), re.M)
    return m.group(1) if m else datetime.date.today().isoformat()


def release_block(version):
    url = f'{REPO_URL}/releases/download/v{version}/MonahServer-{version}-Setup.exe'
    return (f'**Latest release: [v{version}]({REPO_URL}/releases/tag/v{version})** ({release_date(version)}) · '
            f'[MonahServer-{version}-Setup.exe]({url}) · `winget install 72Nation.MonahServer` · '
            f'[changelog]({REPO_URL}/blob/main/docs/CHANGELOG.md)')


def sync_docs(version):
    changed = []
    for path in RELEASE_DOCS:
        text = read(path)
        if not BLOCK.search(text):
            raise SystemExit(f'{os.path.relpath(path, ROOT)} has no <!-- release:start --> block')
        new = BLOCK.sub(lambda m: m.group(1) + release_block(version) + m.group(2), text)
        if new != text:
            write(path, new, has_bom(path))
            changed.append(os.path.relpath(path, ROOT))
    return changed


def section(version):
    log = read(CHANGELOG)
    m = re.search(rf'^## {re.escape(version)}\b.*$', log, re.M)
    if not m:
        return ''
    rest = log[m.end():]
    n = re.search(r'^## ', rest, re.M)
    return rest[:n.start() if n else len(rest)].strip()


def check():
    errors = []
    f = csproj_fields()
    v = f['Version']
    if not v or not SEMVER.match(v):
        errors.append(f'<Version> "{v}" is not MAJOR.FEATURES.FIXES')
    else:
        if f['InformationalVersion'] != v:
            errors.append(f'<InformationalVersion> {f["InformationalVersion"]} != {v}')
        for k in ('AssemblyVersion', 'FileVersion'):
            if f[k] != v + '.0':
                errors.append(f'<{k}> {f[k]} != {v}.0')
        m = re.search(r'#define AppVersion "([^"]*)"', read(ISS))
        if not m or m.group(1) != v:
            errors.append(f'installer AppVersion {m.group(1) if m else None} != {v}')
        tag = last_tag()
        if tag and parse(v) < parse(tag[1:]):
            errors.append(f'csproj {v} is older than the last release {tag}')
        if tag and parse(v) > parse(tag[1:]) or not tag:
            if not section(v):
                errors.append(f'docs/CHANGELOG.md has no "## {v}" entry (add one, or let the release workflow bump it)')
        if tag and parse(v) > parse(tag[1:]):
            a, b, c = parse(tag[1:])
            allowed = {fmt((a + 1, 0, 0)), fmt((a, b + 1, 0)), fmt((a, b, c + 1))}
            if v not in allowed:
                errors.append(f'{v} skips versions after {tag}; the next version is one of {", ".join(sorted(allowed))}')
        for path in RELEASE_DOCS:
            m = BLOCK.search(read(path))
            if not m:
                errors.append(f'{os.path.relpath(path, ROOT)} has no <!-- release:start --> block')
            elif release_block(v) not in m.group(0):
                errors.append(f'{os.path.relpath(path, ROOT)} does not show v{v} (run: python tools/version.py sync-docs)')
    for e in errors:
        print('version check: ' + e, file=sys.stderr)
    if not errors:
        print(f'version check: ok ({v})')
    return 1 if errors else 0


def lint_msg(text):
    lines = [l for l in text.splitlines() if not l.startswith('#')]
    header = next((l for l in lines if l.strip()), '')
    if re.match(r'^(Merge|Revert|fixup!|squash!|amend!)', header):
        return 0
    m = HEADER.match(header)
    if not m or m['type'] not in TYPES:
        print('commit-msg: use Conventional Commits, for example:\n'
              '  feat: add video input to the playground      -> new features number (1.4.2 -> 1.5.0)\n'
              '  fix(gateway): keep usage on 499              -> bug fixes number    (1.4.2 -> 1.4.3)\n'
              '  feat!: new config format                     -> major number        (1.4.2 -> 2.0.0)\n'
              '  docs|chore|ci|build|test|style|refactor: ...  -> no release\n'
              f'Got: "{header}"', file=sys.stderr)
        return 1
    if len(header) > 100:
        print('commit-msg: keep the first line under 100 characters', file=sys.stderr)
        return 1
    return 0


def main(argv):
    if not argv:
        print(__doc__)
        return 0
    cmd = argv[0]
    if cmd == 'current':
        print(current())
    elif cmd == 'plan':
        force = argv[argv.index('--bump') + 1] if '--bump' in argv else None
        p = plan(force)
        out = os.environ.get('GITHUB_OUTPUT')
        if out:
            with open(out, 'a', encoding='utf-8') as f:
                f.write(f"release={'true' if p['release'] else 'false'}\nversion={p['next']}\nbump={p['bump'] or 'none'}\n")
                f.write(f"last_tag={p['last_tag'] or ''}\n")
        print(json.dumps(p, indent=2))
    elif cmd == 'apply':
        notes = ''
        if '--notes-file' in argv:
            notes = read(argv[argv.index('--notes-file') + 1])
        apply(argv[1], notes)
        print(f'version {argv[1]} applied')
    elif cmd == 'sync-docs':
        changed = sync_docs(current())
        print('updated: ' + ', '.join(changed) if changed else 'docs already show ' + current())
    elif cmd == 'notes':
        print(section(argv[1]))
    elif cmd == 'check':
        return check()
    elif cmd == 'lint-msg':
        text = sys.stdin.read() if argv[1] == '-' else read(argv[1])
        return lint_msg(text)
    else:
        print(__doc__)
        return 2
    return 0


if __name__ == '__main__':
    sys.exit(main(sys.argv[1:]))
