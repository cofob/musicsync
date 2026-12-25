param(
    [Parameter(Mandatory=$true)][string]$Queue,
    [Parameter(Mandatory=$true)][string]$Chrome,
    [string]$Angle = 'd3d11'
)
$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force $Queue | Out-Null
$profile = Join-Path $env:TEMP ('ms-parity-chrome-' + [Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory $profile | Out-Null
$browser = Start-Process -PassThru -FilePath $Chrome -ArgumentList @(
    '--headless', '--no-first-run', '--disable-background-networking', '--allow-file-access-from-files',
    "--use-angle=$Angle", '--enable-unsafe-swiftshader', '--remote-debugging-port=0',
    "--user-data-dir=`"$profile`"", 'about:blank'
)
$socket = [System.Net.WebSockets.ClientWebSocket]::new()
$sequence = 0
$utf8 = [System.Text.UTF8Encoding]::new($false)

function Invoke-DevTools([string]$Method, [hashtable]$Parameters, [string]$OutputFile) {
    $script:sequence++
    $id = $script:sequence
    $request = @{id=$id; method=$Method; params=$Parameters} | ConvertTo-Json -Compress -Depth 8
    $bytes = $utf8.GetBytes($request)
    $token = [System.Threading.CancellationTokenSource]::new(70000)
    try {
        $socket.SendAsync([ArraySegment[byte]]::new($bytes), [System.Net.WebSockets.WebSocketMessageType]::Text,
            $true, $token.Token).GetAwaiter().GetResult() | Out-Null
        $buffer = [byte[]]::new(65536)
        while ($true) {
            $stream = [System.IO.MemoryStream]::new()
            try {
                do {
                    $part = $socket.ReceiveAsync([ArraySegment[byte]]::new($buffer), $token.Token).GetAwaiter().GetResult()
                    if ($part.MessageType -eq [System.Net.WebSockets.WebSocketMessageType]::Close) { throw 'Chrome closed the capture socket' }
                    $stream.Write($buffer,0,$part.Count)
                } while (!$part.EndOfMessage)
                if ($OutputFile) {
                    # Hand the CDP message to Python directly. Deserializing
                    # 24 MB of frame data in PowerShell stalls the next job.
                    $prefix = $utf8.GetString($stream.GetBuffer(), 0, [Math]::Min(128, [int]$stream.Length))
                    if ($prefix -match ('^\s*\{\s*"id"\s*:\s*' + $id + '\s*[,}]')) {
                        $file = [IO.File]::Create($OutputFile)
                        try { $stream.WriteTo($file) } finally { $file.Dispose() }
                        return
                    }
                    continue
                }
                $response = $utf8.GetString($stream.ToArray()) | ConvertFrom-Json
            } finally { $stream.Dispose() }
            if ($response.id -eq $id) {
                if ($response.error) { throw $response.error.message }
                return $response.result
            }
        }
    } finally { $token.Dispose() }
}

try {
    $portFile = Join-Path $profile 'DevToolsActivePort'
    $deadline = [DateTime]::UtcNow.AddSeconds(15)
    while (!(Test-Path $portFile)) {
        if ([DateTime]::UtcNow -gt $deadline) { throw 'Chrome did not initialize' }
        Start-Sleep -Milliseconds 100
    }
    $port = (Get-Content $portFile)[0]
    $target = $null
    while (!$target) {
        $targets = Invoke-RestMethod "http://127.0.0.1:$port/json/list"
        $target = @($targets | Where-Object { $_.type -eq 'page' })[0]
        if ([DateTime]::UtcNow -gt $deadline) { throw 'Chrome capture page did not initialize' }
        if (!$target) { Start-Sleep -Milliseconds 100 }
    }
    $socket.ConnectAsync([Uri]$target.webSocketDebuggerUrl, [System.Threading.CancellationToken]::None).GetAwaiter().GetResult() | Out-Null
    [IO.File]::WriteAllText((Join-Path $Queue 'ready'), $port, $utf8)
    while (!(Test-Path (Join-Path $Queue 'stop'))) {
        $job = Get-ChildItem $Queue -Filter '*.request.json' | Sort-Object Name | Select-Object -First 1
        if (!$job) { Start-Sleep -Milliseconds 100; continue }
        $responsePath = $job.FullName.Replace('.request.json','.response.json')
        try {
            $capture = Get-Content -Raw -LiteralPath $job.FullName | ConvertFrom-Json
            $navigation = Invoke-DevTools 'Page.navigate' @{url=$capture.uri}
            if ($navigation.errorText) { throw $navigation.errorText }
            $uriLiteral = ConvertTo-Json -Compress ([string]$capture.uri)
            $expression = "location.href === new URL($uriLiteral).href ? (document.getElementById('capture-result')?.textContent?.length || 0) : 0"
            $deadline = [DateTime]::UtcNow.AddSeconds(60)
            do {
                Start-Sleep -Milliseconds 100
                $probe = Invoke-DevTools 'Runtime.evaluate' @{expression=$expression;returnByValue=$true}
                if ([DateTime]::UtcNow -gt $deadline) { throw 'Butterchurn capture timed out' }
            } while (!$probe.result.value)
            Invoke-DevTools 'Runtime.evaluate' @{
                expression='JSON.parse(document.getElementById("capture-result").textContent)'
                returnByValue=$true
            } ($responsePath+'.tmp')
        } catch {
            $answer = @{error=$_.Exception.Message} | ConvertTo-Json -Compress
            [IO.File]::WriteAllText($responsePath+'.tmp',$answer,$utf8)
        }
        if (!(Test-Path -LiteralPath $job.FullName)) {
            Remove-Item -LiteralPath ($responsePath+'.tmp') -ErrorAction SilentlyContinue
            continue
        }
        Move-Item -LiteralPath ($responsePath+'.tmp') -Destination $responsePath
        Remove-Item -LiteralPath $job.FullName -ErrorAction SilentlyContinue
        if ($socket.State -ne [System.Net.WebSockets.WebSocketState]::Open) { throw 'Chrome capture socket closed' }
    }
} finally {
    $socket.Dispose()
    if (!$browser.HasExited) { Stop-Process -Id $browser.Id }
    Remove-Item (Join-Path $Queue 'ready') -ErrorAction SilentlyContinue
    Remove-Item -Recurse -Force -LiteralPath $profile -ErrorAction SilentlyContinue
}
