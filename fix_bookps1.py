import re
path = r"D:\lab\github\books\book.ps1"
with open(path, "r") as f:
    content = f.read()
old_py = "$Python = chr(39) + python + chr(39)"
new_py = old_py + chr(10) + chr(10) + chr(35) + chr(32) + chr(45) + chr(45) + chr(32) + chr(71) + chr(108) + chr(111) + chr(98) + chr(97) + chr(108) + chr(32) + chr(99) + chr(111) + chr(110) + chr(102) + chr(105) + chr(103) + chr(117) + chr(114) + chr(97) + chr(116) + chr(105) + chr(111) + chr(110) + chr(32) + chr(102) + chr(105) + chr(108) + chr(101) + chr(45) + chr(45) + chr(10) + chr(35) + chr(32) + chr(115) + chr(105) + chr(110) + chr(103) + chr(108) + chr(101) + chr(32) + chr(115) + chr(111) + chr(117) + chr(114) + chr(99) + chr(101) + chr(32) + chr(111) + chr(102) + chr(32) + chr(116) + chr(114) + chr(117) + chr(116) + chr(104) + chr(32) + chr(32) + chr(97) + chr(110) + chr(100) + chr(32) + chr(97) + chr(108) + chr(108) + chr(32) + chr(102) + chr(114) + chr(97) + chr(109) + chr(101) + chr(119) + chr(111) + chr(114) + chr(107) + chr(45) + chr(114) + chr(101) + chr(108) + chr(97) + chr(116) + chr(101) + chr(100) + chr(32) + chr(115) + chr(101) + chr(116) + chr(116) + chr(105) + chr(110) + chr(103) + chr(115) + chr(46) + chr(10) + chr(36) + chr(67) + chr(111) + chr(110) + chr(102) + chr(105) + chr(103) + chr(74) + chr(115) + chr(111) + chr(110) + chr(80) + chr(97) + chr(116) + chr(104) + chr(32) + chr(61) + chr(32) + chr(74) + chr(111) + chr(105) + chr(110) + chr(45) + chr(80) + chr(97) + chr(116) + chr(104) + chr(32) + chr(36) + chr(82) + chr(101) + chr(112) + chr(111) + chr(111) + chr(114) + chr(116) + chr(32) + chr(43) + chr(32) + chr(39) + chr(119) + chr(114) + chr(105) + chr(116) + chr(101) + chr(114) + chr(92) + chr(92) + chr(99) + chr(111) + chr(110) + chr(102) + chr(105) + chr(103) + chr(46) + chr(106) + chr(115) + chr(111) + chr(110) + chr(39)
content = content.replace(old_py, new_py)

old_dispatch = "# Main dispatch"
new_funcs = """function Get-GlobalConfig {
    param([string]$Key)
    if (-not (Test-Path $ConfigJsonPath)) { throw "config.json not found at $ConfigJsonPath" }
    $config = Get-Content $ConfigJsonPath -Raw | ConvertFrom-Json
    if ($Key) {
        $parts = $Key -split "\."
        $value = $config
        foreach ($part in $parts) {
            if ($value.PSObject.Properties.Name -contains $part) {
