param([string]$S,[string]$W,[string]$Only)
# Run the official (stock) or our (direct) image through RyDirect.java with Ghidra headless, using private settings folders.
Set-Content -Encoding ascii "$S\ghidra_out\stdin.txt" ''
$env:APPDATA="$S\ghidra_home\Roaming"; $env:LOCALAPPDATA="$S\ghidra_home\Local"; $env:TEMP="$S\ghidra_home\Temp"; $env:TMP=$env:TEMP
$g=Join-Path $env:GHIDRA_HOME 'support\analyzeHeadless.bat'      # GHIDRA_HOME and JAVA_HOME come from run_tests.sh
$f=$S -replace '\\','/'
foreach($v in @('stock',"$W\RT75PRO_official_251211.bin"),@('direct',"$W\firmware\RT75PRO_custom_v6.bin")){
  if($v[0] -ne $Only){continue}
  Remove-Item "$S\emu\$($v[0]).tsv" -ErrorAction SilentlyContinue
  $a=@("`"$S\ghidra_proj`"","EMU_$($v[0])",'-import',"`"$($v[1])`"",'-overwrite','-noanalysis','-loader','BinaryLoader','-loader-baseAddr','0x08000000','-processor','ARM:LE:32:Cortex','-scriptPath',"`"$S\tools`"",'-preScript','RyPrep.java','-postScript','RyDirect.java',"`"$f/emu/$($v[0]).tsv`"","`"$f/emu/script.txt`"")
  $sw=[Diagnostics.Stopwatch]::StartNew()
  $p=Start-Process -FilePath $g -ArgumentList $a -NoNewWindow -Wait -PassThru -RedirectStandardInput "$S\ghidra_out\stdin.txt" -RedirectStandardOutput "$S\emu\$($v[0]).log" -RedirectStandardError "$S\emu\$($v[0]).err"
  "$($v[0]): exit $($p.ExitCode), $([int]$sw.Elapsed.TotalSeconds)s"
  Select-String -Path "$S\emu\$($v[0]).log" -Pattern 'RyDirect.java>|ERROR|Exception|error:' | Select-Object -First 8 | ForEach-Object Line
  if(Test-Path "$S\emu\$($v[0]).tsv"){ (Get-Content "$S\emu\$($v[0]).tsv" | ForEach-Object { $_.Split("`t")[0] } | Group-Object | ForEach-Object { "$($_.Name)=$($_.Count)" }) -join ' ' }
}
