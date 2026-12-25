param(
  [string]$Project = "ridebooking-full",
  [string]$Api = "http://localhost:5050",
  [string]$EnvFile = ".env.example"
)

$ErrorActionPreference = "Stop"
$compose = @("--env-file", $EnvFile, "-p", $Project, "-f", "docker-compose.yml")
$suffix = [Guid]::NewGuid().ToString("N").Substring(0, 10)
try {
  & docker compose @compose stop matching-worker notifications rabbitmq
  if ($LASTEXITCODE -ne 0) { throw "Không dừng được các dịch vụ kiểm tra." }
  $registration = @{
    name = "Kiểm tra phục hồi"
    email = "recovery-$suffix@example.test"
    password = "Recovery-Password-123!"
  } | ConvertTo-Json
  $account = Invoke-RestMethod -Method Post -Uri "$Api/auth/register" -ContentType "application/json" -Body $registration -SessionVariable passengerSession
  $body = @{
    userId = $account.passengerId
    pickup = "Điểm phục hồi A"
    destination = "Điểm phục hồi B"
    distanceKm = 1
  } | ConvertTo-Json
  $trip = Invoke-RestMethod -Method Post -Uri "$Api/trips" -ContentType "application/json" -Body $body -WebSession $passengerSession
  if ($trip.status -ne "Requested") { throw "Chuyến không ở trạng thái chờ khi broker dừng." }
  & docker compose @compose up -d rabbitmq matching-worker notifications
  if ($LASTEXITCODE -ne 0) { throw "Không khởi động lại được các dịch vụ." }
  $deadline = (Get-Date).AddSeconds(90)
  do {
    Start-Sleep -Seconds 2
    $current = Invoke-RestMethod -Uri "$Api/trips/$($trip.id)" -WebSession $passengerSession
  } while ($current.status -eq "Requested" -and (Get-Date) -lt $deadline)
  if ($current.status -ne "Matched") { throw "Chuyến chưa được ghép sau khi khôi phục broker." }
  Write-Output "PASS phục hồi RabbitMQ và Worker. Chuyến $($trip.id) đã được ghép."
} finally {
  & docker compose @compose up -d rabbitmq matching-worker notifications
}
