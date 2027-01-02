# Every use case written down so far (tests/voice/*_cases.json), typed into an installed Bolt one after the other. GitHub's PCs have no AI key, no
# battery, no Bluetooth and no apps like WhatsApp: a request that needs the AI must end with an honest "add your own key", and counts apart.
param([Parameter(Mandatory)][string]$Setup, [string]$Out, [Parameter(Mandatory)][string]$Cases)
. "$PSScriptRoot\common.ps1" -Setup $Setup -Out $Out -Title "Use cases: $Cases"
try {
    Check 'Installs' ((Install) -eq 0); Settings '{"PhoneControl": false}'; $s = StartBolt; Check 'Starts and listens' ($null -ne $s.Ready) "$($s.Secs) s"
    $first = (Get-Process Bolt).Id; $all = @(); $extra = @()
    foreach ($c in $Cases.Split(',')) {
        $w = "$repo\tests\voice\results"; Remove-Item $w -Recurse -Force -ErrorAction SilentlyContinue
        & python -I -X utf8 "$repo\tests\voice\run_voice_tests.py" "$repo\tests\voice\${c}_cases.json" | Out-Host
        $r = Get-ChildItem "$w\*.json" | Select-Object -First 1; if (-not $r) { Check "$c ran" $false; continue }
        $got = Get-Content $r.FullName -Raw | ConvertFrom-Json; Copy-Item $r.FullName "$Out\$c.json"; $all += $got
        $ai = @($got | Where-Object { -not $_.pass -and "$($_.answer) $($_.status)" -match "Groq key|can.t do that yet" }); $pass = @($got | Where-Object pass); $bad = @($got | Where-Object { -not $_.pass -and $_ -notin $ai })
        Check "${c}: nothing wrong besides what needs the AI" ($bad.Count -eq 0) "$($pass.Count) right, $($ai.Count) need the AI key, $($bad.Count) wrong, of $($got.Count)"
        $extra += $bad | ForEach-Object { "- **$c / $($_.id)** said '$($_.say)': $($_.status), '$($_.answer)' ($($_.problems -join '; '))" }
    }
    Check 'Bolt never crashed or restarted' ((Alive) -and (Get-Process Bolt).Id -eq $first)
    $t = Troubles; Check 'Nothing went wrong inside' ($t.Count -eq 0) "$($t.Count): $($t | Select-Object -First 3)"
} catch { Check 'The test itself got to its end' $false "$_ at line $($_.InvocationInfo.ScriptLineNumber)" } finally { Finish (@('', '### Wrong', '') + $extra) }
