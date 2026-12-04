param([string]$Name, [int]$Index = 0)
# Invokes a button in the Monah Server window by its automation name (UI test helper).
# -Index picks the n-th match (0-based) when several elements share the name.
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$p = Get-Process MonahServer | Select -First 1
$root = [System.Windows.Automation.AutomationElement]::FromHandle($p.MainWindowHandle)
$cond = New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::NameProperty), $Name
$all = $root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $cond)
$act = @($all | Where-Object { $_.GetSupportedPatterns() | Where-Object { $_.ProgrammaticName -match 'InvokePattern|SelectionItemPattern|TogglePattern' } })
$el = if ($act.Count -gt $Index) { $act[$Index] } else { $null }
if (-not $el) { throw "element '$Name' not found" }
$o = $null
if ($el.TryGetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern, [ref]$o)) { $o.Invoke() }
elseif ($el.TryGetCurrentPattern([System.Windows.Automation.SelectionItemPattern]::Pattern, [ref]$o)) { $o.Select() }
elseif ($el.TryGetCurrentPattern([System.Windows.Automation.TogglePattern]::Pattern, [ref]$o)) { $o.Toggle() }
else { throw "no invoke/select/toggle pattern" }
"invoked $Name"

