<#
Dockhand Connect demo in PowerShell (7+ or Windows PowerShell 5.1).

Adds the action "Demo hello" to Dockhand. Put it on a key in the editor (group "Demo") and press
it: the key shows the greeting you typed in its options, and the script prints the press.

    .\demo.ps1

The first run asks you to allow "Demo" in a Windows dialog.
#>
$base = 'http://127.0.0.1:8766/v1'
$tokenFile = Join-Path $PSScriptRoot 'demo-token.txt'
$token = if (Test-Path $tokenFile) { (Get-Content $tokenFile -Raw).Trim() } else { $null }

# Register. With the saved token there is no dialog; without it Dockhand asks the user.
$headers = @{}
if ($token) { $headers.Authorization = "Bearer $token" }
$answer = Invoke-RestMethod -Method Post "$base/apps" -Headers $headers -ContentType 'application/json' `
    -Body (@{ app = 'demo'; name = 'Demo' } | ConvertTo-Json) -TimeoutSec 70
if ($answer.token) { $token = $answer.token; Set-Content $tokenFile $token }
$headers = @{ Authorization = "Bearer $token" }

# Declare the action and its options.
$actions = @{ actions = @(@{
    id = 'hello'; name = 'Demo hello'; icon = 'hand'; live = $true
    options = @(@{ key = 'greeting'; label = 'Greeting'; type = 'text'; default = 'Hello'; maxLength = 12 })
}) } | ConvertTo-Json -Depth 6
Invoke-RestMethod -Method Put "$base/apps/demo/actions" -Headers $headers -ContentType 'application/json' -Body $actions | Out-Null
Write-Host 'Connected. Put "Demo hello" on a key in the Dockhand editor and press it.'

# Listen. The response stays open; every event is a line "data: {json}".
$client = [System.Net.Http.HttpClient]::new()
$client.Timeout = [System.Threading.Timeout]::InfiniteTimeSpan
$request = [System.Net.Http.HttpRequestMessage]::new('GET', "$base/apps/demo/events")
$request.Headers.Authorization = [System.Net.Http.Headers.AuthenticationHeaderValue]::new('Bearer', $token)
$response = $client.Send($request, 'ResponseHeadersRead')
$reader = [System.IO.StreamReader]::new($response.Content.ReadAsStream())
while (-not $reader.EndOfStream) {
    $line = $reader.ReadLine()
    if (-not $line.StartsWith('data: ')) { continue }
    $event = $line.Substring(6) | ConvertFrom-Json
    if ($event.event -eq 'press') {
        Write-Host "Pressed on $($event.instance): $($event.options.greeting)"
        $instance = [uri]::EscapeDataString($event.instance)
        $state = @{ value = $event.options.greeting; title = 'Demo' } | ConvertTo-Json
        Invoke-RestMethod -Method Put "$base/apps/demo/instances/$instance/state" -Headers $headers -ContentType 'application/json' -Body $state | Out-Null
    }
}
