# Shows Monah Server's release download counts and repo stats from GitHub (no sign-in needed).
#   powershell -File tools\downloads.ps1 [-Repo ross-sec/monah-server]
# The daily history is on the "stats" branch (stats/README.md), written by .github/workflows/download-stats.yml.
param([string]$Repo = 'ross-sec/monah-server')
$ErrorActionPreference = 'Stop'
$h = @{ 'User-Agent' = 'MonahServer-downloads'; Accept = 'application/vnd.github+json' }
$repoInfo = Invoke-RestMethod "https://api.github.com/repos/$Repo" -Headers $h
$rels = Invoke-RestMethod "https://api.github.com/repos/$Repo/releases?per_page=100" -Headers $h
$rows = foreach ($r in $rels) { foreach ($a in $r.assets) { if ($a.name -like '*.exe') { [pscustomobject]@{ Version = $r.tag_name; Published = ([datetime]$r.published_at).ToString('yyyy-MM-dd'); Asset = $a.name; Downloads = $a.download_count } } } }
$rows | Format-Table -AutoSize
"Total installer downloads: $(($rows | Measure-Object Downloads -Sum).Sum)"
"Stars: $($repoInfo.stargazers_count)  Forks: $($repoInfo.forks_count)  Watchers: $($repoInfo.subscribers_count)"
