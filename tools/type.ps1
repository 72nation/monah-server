param([string]$Name, [string]$Text, [int]$Index = 0)
# Sets the text of an edit box in the Monah Server window, found by its automation name or placeholder (UI test helper).
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes
$p = Get-Process MonahServer | Select -First 1
$root = [System.Windows.Automation.AutomationElement]::FromHandle($p.MainWindowHandle)
$type = New-Object System.Windows.Automation.PropertyCondition ([System.Windows.Automation.AutomationElement]::ControlTypeProperty), ([System.Windows.Automation.ControlType]::Edit)
$all = @($root.FindAll([System.Windows.Automation.TreeScope]::Descendants, $type) | Where-Object { $_.Current.Name -like "*$Name*" -or $_.Current.HelpText -like "*$Name*" })
if ($all.Count -le $Index) { throw "edit '$Name' not found" }
$o = $null
if (-not $all[$Index].TryGetCurrentPattern([System.Windows.Automation.ValuePattern]::Pattern, [ref]$o)) { throw "no value pattern" }
$o.SetValue($Text)
"typed into $Name"
