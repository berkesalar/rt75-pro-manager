param([string]$S,[string]$W)
Set-Content -Encoding ascii "$S\ghidra_out\stdin.txt" ''
$env:APPDATA="$S\ghidra_home\Roaming"; $env:LOCALAPPDATA="$S\ghidra_home\Local"; $env:TEMP="$S\ghidra_home\Temp"; $env:TMP=$env:TEMP
$g=Join-Path $env:GHIDRA_HOME 'support\analyzeHeadless.bat'      # GHIDRA_HOME and JAVA_HOME come from run_tests.sh
$f=$S -replace '\\','/'
Remove-Item "$S\emu\port.txt" -ErrorAction SilentlyContinue
$a=@("`"$S\ghidra_proj`"","EMU_kb",'-import',"`"$W\RT75PRO_official_251211.bin`"",'-overwrite','-noanalysis','-loader','BinaryLoader','-loader-baseAddr','0x08000000','-processor','ARM:LE:32:Cortex','-scriptPath',"`"$S\tools`"",'-preScript','RyPrep.java','-postScript','RyKeyboard.java',"`"$f/emu/port.txt`"")
$p=Start-Process -FilePath $g -ArgumentList $a -NoNewWindow -Wait -PassThru -RedirectStandardInput "$S\ghidra_out\stdin.txt" -RedirectStandardOutput "$S\emu\kb.log" -RedirectStandardError "$S\emu\kb.err"
Select-String -Path "$S\emu\kb.log" -Pattern 'RyKeyboard.java>|ERROR|Exception|error:' | Select-Object -First 12 | ForEach-Object Line
