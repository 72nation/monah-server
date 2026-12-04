"""Builds the GitHub wiki from docs/ (the docs folder stays the source of truth).

  python tools/wiki-sync.py <wiki-clone-dir>

Writes one page per doc, plus Home, _Sidebar and _Footer, and rewrites links between docs to wiki page links and
links to source files to GitHub URLs. Run by .github/workflows/wiki.yml on every push that changes the docs.
"""
import os
import re
import sys

ROOT = os.path.abspath(os.path.join(os.path.dirname(__file__), '..'))
REPO = 'https://github.com/' + os.environ.get('GITHUB_REPOSITORY', 'ross-sec/monah-server')
PAGES = [  # (source, wiki page, sidebar title)
    ('docs/USER-GUIDE.md', 'User-Guide', 'User guide'),
    ('docs/PAGES.md', 'App-Pages', 'App pages'),
    ('docs/API.md', 'API', 'API reference'),
    ('docs/CONFIG.md', 'Configuration', 'Configuration'),
    ('docs/SECURITY.md', 'Security', 'Security'),
    ('docs/TROUBLESHOOTING.md', 'Troubleshooting', 'Troubleshooting'),
    ('docs/PRIVACY.md', 'Privacy-Policy', 'Privacy policy'),
    ('docs/ARCHITECTURE.md', 'Architecture', 'Architecture'),
    ('docs/DEVELOPMENT.md', 'Development', 'Development'),
    ('docs/CODE-REFERENCE.md', 'Code-Reference', 'Code reference'),
    ('AGENTS.md', 'Coding-Agents', 'For coding agents'),
    ('docs/CHANGELOG.md', 'Changelog', 'Changelog'),
]
BY_FILE = {os.path.normpath(src).lower(): page for src, page, _ in PAGES}
LINK = re.compile(r'(?<!!)\[([^\]]*)\]\(([^)\s]+)\)')
IMG = re.compile(r'!\[([^\]]*)\]\(([^)\s]+)\)')


def rewrite(text, src):
    base = os.path.dirname(src)

    def target(url):
        if re.match(r'^[a-z]+:', url) or url.startswith('#'):
            return url
        path, _, anchor = url.partition('#')
        rel = os.path.normpath(os.path.join(base, path)).replace('\\', '/')
        page = BY_FILE.get(os.path.normpath(rel).lower())
        if page:
            return page + ('#' + anchor if anchor else '')
        if rel.lower() == 'readme.md':
            return 'Home'
        kind = 'tree' if path.endswith('/') or os.path.isdir(os.path.join(ROOT, rel)) else 'blob'
        return f'{REPO}/{kind}/main/{rel}' + ('#' + anchor if anchor else '')

    text = IMG.sub(lambda m: f'![{m[1]}]({m[2] if re.match("^[a-z]+:", m[2]) else REPO + "/raw/main/" + os.path.normpath(os.path.join(base, m[2])).replace(chr(92), "/")})', text)
    text = re.sub(r'(<img\s[^>]*?src=")([^":]+)(")',
                  lambda m: m[1] + REPO + '/raw/main/' + os.path.normpath(os.path.join(base, m[2])).replace(chr(92), '/') + m[3], text)
    text = re.sub(r'(<a\s[^>]*?href=")([^":#]+)(")', lambda m: m[1] + target(m[2]) + m[3], text)
    return LINK.sub(lambda m: f'[{m[1]}]({target(m[2])})', text)


def main(out):
    readme = open(os.path.join(ROOT, 'README.md'), encoding='utf-8-sig').read()
    home = rewrite(readme, 'README.md')
    home += '\n\n---\n\n## Wiki pages\n\n' + '\n'.join(f'- [{title}]({page})' for _, page, title in PAGES) + '\n'
    files = {'Home.md': home}
    for src, page, _ in PAGES:
        text = open(os.path.join(ROOT, src), encoding='utf-8-sig').read()
        note = f'> This page is generated from [`{src}`]({REPO}/blob/main/{src}). Edit it there, not in the wiki.\n\n'
        files[page + '.md'] = note + rewrite(text, src)
    files['_Sidebar.md'] = ('**[Monah Server](Home)**\n\n'
                            f'- [Download]({REPO}/releases/latest)\n'
                            + '\n'.join(f'- [{title}]({page})' for _, page, title in PAGES)
                            + f'\n\n[Source code]({REPO}) · [Issues]({REPO}/issues)\n')
    files['_Footer.md'] = ('Monah Server by Andre Ross · [72Nation LLC](https://72nation.com) · MIT License · '
                           'Support: [ross@72nation.com](mailto:ross@72nation.com)\n')
    for name, text in files.items():
        with open(os.path.join(out, name), 'w', encoding='utf-8', newline='\n') as f:
            f.write(text)
    print(f'{len(files)} wiki pages written to {out}')


if __name__ == '__main__':
    if len(sys.argv) != 2 or not os.path.isdir(sys.argv[1]):
        sys.exit(__doc__)
    main(sys.argv[1])
