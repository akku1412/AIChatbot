# One-time setup: lets the AIChat API on Render send sign-in emails through the Gmail API (free, over HTTPS;
# Render's free plan blocks SMTP). Run by double-clicking set-gmail-render.cmd.
#   1. You approve "send email as you" for your Gmail account in the browser.
#   2. A test email is sent to that address.
#   3. The values are set on the Render service and a redeploy starts.
# Secrets are typed hidden and only sent to Google and Render; nothing is written to the project folder.
$ErrorActionPreference = 'Stop'
$serviceName = 'aichatbot-api'
$scope = 'https://www.googleapis.com/auth/gmail.send'

function Read-Secret([string]$prompt) {
    $secure = Read-Host $prompt -AsSecureString
    $bstr = [Runtime.InteropServices.Marshal]::SecureStringToBSTR($secure)
    try { return [Runtime.InteropServices.Marshal]::PtrToStringBSTR($bstr).Trim() }
    finally { [Runtime.InteropServices.Marshal]::ZeroFreeBSTR($bstr) }
}

function Stop-WithError([string]$message) {
    Write-Host ''
    Write-Host "  $message" -ForegroundColor Red
    Write-Host '  Nothing was changed on Render.'
    exit 1
}

function ConvertTo-Base64Url([byte[]]$bytes) {
    [Convert]::ToBase64String($bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_')
}

function Get-ErrorBody($err) {
    if ($err.ErrorDetails -and $err.ErrorDetails.Message) { return $err.ErrorDetails.Message }
    return $err.Exception.Message
}

[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
Add-Type -AssemblyName System.Web

Write-Host ''
Write-Host '  Gmail API email setup for the AIChat API on Render' -ForegroundColor Cyan
Write-Host ''
Write-Host '  Before you start, in Google Cloud Console (the project with your Google sign-in client):'
Write-Host '    a. APIs & Services -> Library -> "Gmail API" -> Enable.'
Write-Host '    b. Google Auth Platform -> Audience -> Publish app ("In production"),'
Write-Host '       otherwise Google cancels the access after 7 days.'
Write-Host '    c. Google Auth Platform -> Clients -> Create client -> Application type "Desktop app".'
Write-Host '       Copy its Client ID and Client secret.'
Write-Host ''

$fromEmail = (Read-Host '  Gmail address that sends the codes').Trim()
if ($fromEmail -notmatch '^[^@\s]+@[^@\s]+\.[^@\s]+$') { Stop-WithError 'That is not an email address.' }
$clientId = (Read-Host '  Desktop client ID (ends with .apps.googleusercontent.com)').Trim()
if (-not $clientId.EndsWith('.apps.googleusercontent.com')) { Stop-WithError 'That does not look like a Google client ID.' }
$clientSecret = Read-Secret '  Desktop client secret (hidden)'
if (-not $clientSecret) { Stop-WithError 'The client secret is empty.' }

# ---- 1. Browser approval (OAuth with PKCE, answered on a local port) ----
$tcp = New-Object Net.Sockets.TcpListener([Net.IPAddress]::Loopback, 0)
$tcp.Start(); $port = $tcp.LocalEndpoint.Port; $tcp.Stop()
$redirectUri = "http://localhost:$port/"

$rng = [Security.Cryptography.RandomNumberGenerator]::Create()
$buf = New-Object byte[] 32; $rng.GetBytes($buf); $verifier = ConvertTo-Base64Url $buf
$buf = New-Object byte[] 16; $rng.GetBytes($buf); $state = ConvertTo-Base64Url $buf
$sha = [Security.Cryptography.SHA256]::Create()
$challenge = ConvertTo-Base64Url ($sha.ComputeHash([Text.Encoding]::ASCII.GetBytes($verifier)))

$authUrl = 'https://accounts.google.com/o/oauth2/v2/auth' +
    "?client_id=$([Uri]::EscapeDataString($clientId))" +
    "&redirect_uri=$([Uri]::EscapeDataString($redirectUri))" +
    '&response_type=code' +
    "&scope=$([Uri]::EscapeDataString($scope))" +
    '&access_type=offline&prompt=consent' +
    "&login_hint=$([Uri]::EscapeDataString($fromEmail))" +
    "&state=$state&code_challenge=$challenge&code_challenge_method=S256"

$listener = New-Object Net.HttpListener
$listener.Prefixes.Add($redirectUri)
$listener.Start()
Write-Host ''
Write-Host "  Opening the browser. Sign in as $fromEmail and allow sending email." -ForegroundColor Cyan
Write-Host '  If Google says the app is not verified: Advanced -> Go to ... (unsafe). It is your own app.'
Start-Process $authUrl

$task = $listener.GetContextAsync()
if (-not $task.Wait([TimeSpan]::FromMinutes(5))) { $listener.Stop(); Stop-WithError 'No answer from the browser within 5 minutes.' }
$context = $task.Result
$query = [Web.HttpUtility]::ParseQueryString($context.Request.Url.Query)
$page = [Text.Encoding]::UTF8.GetBytes('<html><body style="font-family:sans-serif"><h2>Done. You can close this tab and return to the setup window.</h2></body></html>')
$context.Response.ContentType = 'text/html; charset=utf-8'
$context.Response.OutputStream.Write($page, 0, $page.Length)
$context.Response.Close()
$listener.Stop()

if ($query['error']) { Stop-WithError "Google returned: $($query['error'])" }
if ($query['state'] -ne $state) { Stop-WithError 'The browser answer did not match this setup (state mismatch).' }
$code = $query['code']

try {
    $token = Invoke-RestMethod -Method Post -Uri 'https://oauth2.googleapis.com/token' -TimeoutSec 30 -Body @{
        grant_type    = 'authorization_code'
        code          = $code
        client_id     = $clientId
        client_secret = $clientSecret
        redirect_uri  = $redirectUri
        code_verifier = $verifier
    }
}
catch { Stop-WithError "Google refused the approval code: $(Get-ErrorBody $_)" }
if (-not $token.refresh_token) { Stop-WithError 'Google did not return a refresh token. Run this again.' }
Write-Host '  Access approved.' -ForegroundColor Green

# ---- 2. Test email ----
$mime = "From: AIChat <$fromEmail>`r`nTo: <$fromEmail>`r`nSubject: AIChat email setup works`r`n" +
    "MIME-Version: 1.0`r`nContent-Type: text/plain; charset=utf-8`r`n`r`n" +
    "This test email was sent through the Gmail API. The AIChat API on Render will send sign-in codes the same way.`r`n"
$raw = ConvertTo-Base64Url ([Text.Encoding]::UTF8.GetBytes($mime))
try {
    Invoke-RestMethod -Method Post -Uri 'https://gmail.googleapis.com/gmail/v1/users/me/messages/send' -TimeoutSec 30 `
        -Headers @{ Authorization = "Bearer $($token.access_token)" } -ContentType 'application/json' `
        -Body (@{ raw = $raw } | ConvertTo-Json) | Out-Null
}
catch {
    $body = Get-ErrorBody $_
    if ($body -match 'has not been used|is disabled|SERVICE_DISABLED') { Stop-WithError 'The Gmail API is not enabled. Do step a above, wait a minute, and run this again.' }
    Stop-WithError "The test email failed: $body"
}
Write-Host "  Test email sent to $fromEmail." -ForegroundColor Green

# ---- 3. Render ----
Write-Host ''
Write-Host '  Render: Account Settings -> API Keys -> Create API Key (starts with rnd_).'
$renderKey = Read-Secret '  Paste the Render API key and press Enter'
$renderHeaders = @{ Authorization = "Bearer $renderKey"; Accept = 'application/json' }

try { $found = Invoke-RestMethod -Uri "https://api.render.com/v1/services?name=$serviceName&limit=20" -Headers $renderHeaders -TimeoutSec 30 }
catch { Stop-WithError "Render refused the key: $(Get-ErrorBody $_)" }
$service = $found | ForEach-Object { $_.service } | Where-Object { $_.name -eq $serviceName } | Select-Object -First 1
if (-not $service) { Stop-WithError "No Render service named $serviceName was found for this API key." }
Write-Host "  Found Render service $serviceName." -ForegroundColor Green

$vars = [ordered]@{
    'Email__Provider'        = 'Gmail'
    'GmailApi__ClientId'     = $clientId
    'GmailApi__ClientSecret' = $clientSecret
    'GmailApi__RefreshToken' = $token.refresh_token
    'GmailApi__FromEmail'    = $fromEmail
}
foreach ($name in $vars.Keys) {
    try {
        Invoke-RestMethod -Method Put -Uri "https://api.render.com/v1/services/$($service.id)/env-vars/$name" `
            -Headers $renderHeaders -ContentType 'application/json' -Body (@{ value = $vars[$name] } | ConvertTo-Json) -TimeoutSec 30 | Out-Null
        Write-Host "  Set $name." -ForegroundColor Green
    }
    catch {
        Write-Host "  Could not set $name on Render: $(Get-ErrorBody $_)" -ForegroundColor Red
        Write-Host '  Set the remaining values by hand: aichatbot-api -> Environment.'
        exit 1
    }
}

try {
    Invoke-RestMethod -Method Post -Uri "https://api.render.com/v1/services/$($service.id)/deploys" `
        -Headers $renderHeaders -ContentType 'application/json' -Body '{}' -TimeoutSec 30 | Out-Null
    Write-Host '  Redeploy started. It takes a few minutes; then sign-in codes are sent from Render.' -ForegroundColor Green
}
catch {
    Write-Host "  The settings are saved, but the redeploy could not start: $(Get-ErrorBody $_)" -ForegroundColor Yellow
    Write-Host '  Start it in the Render dashboard: aichatbot-api -> Manual Deploy -> Deploy latest commit.'
}
