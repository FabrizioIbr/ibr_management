<#
.SYNOPSIS
    Captura el estado de la máquina y de SQL Server en el momento exacto en que
    las conexiones a 127.0.0.1,1433 se cuelgan en el pre-login.

.DESCRIPTION
    Pensado para ejecutarse MIENTRAS ocurre el fallo. Escribe todo en la consola
    y en un archivo en el Escritorio para poder analizarlo después.

    Interpretación rápida de la sección 6:
      - "TCP OK" + todo lo demás colgado  -> SQL Server acepta el socket pero no
        procesa el login (workers/scheduler del servidor, no la red).
      - "TCP sin respuesta"               -> el backlog está lleno o no hay quien
        atienda: instancia colgada o listener atascado.
      - "TCP FALLO" rápido (ConnectionRefused) -> no hay listener en 1433.

.EXAMPLE
    powershell -ExecutionPolicy Bypass -File .\tools\sqldiag-1433.ps1
#>

$ErrorActionPreference = 'SilentlyContinue'
$log = Join-Path ([Environment]::GetFolderPath('Desktop')) ("sqldiag_{0}.txt" -f (Get-Date -Format 'yyyyMMdd_HHmmss'))
Start-Transcript -Path $log | Out-Null

function Section($t) { "`n===== $t =====" }

Section "0. Cuándo y dónde"
"Fecha local : {0}" -f (Get-Date).ToString('o')
"Zona        : {0}" -f (Get-TimeZone).Id
"Equipo      : {0}  (núcleos lógicos: {1})" -f $env:COMPUTERNAME, [Environment]::ProcessorCount
Get-CimInstance Win32_OperatingSystem |
    Select-Object LastBootUpTime, @{n = 'RAM_total_GB'; e = { [math]::Round($_.TotalVisibleMemorySize / 1MB, 1) } },
                  @{n = 'RAM_libre_GB'; e = { [math]::Round($_.FreePhysicalMemory / 1MB, 1) } } |
    Format-List

Section "1. Servicios de SQL Server / Docker / WSL"
Get-Service -Name 'MSSQL*', 'SQLAgent*', 'SQLBrowser', 'SQLWriter', 'SQLTELEMETRY*',
                  'Docker*', 'com.docker*', 'WSLService', 'LxssManager' |
    Select-Object Name, Status, StartType | Format-Table -AutoSize

"--- binario / instancia (revela edición y version) ---"
Get-CimInstance Win32_Service -Filter "Name LIKE 'MSSQL%'" |
    Select-Object Name, State, StartName, PathName | Format-List

Section "2. Procesos sospechosos"
Get-Process sqlservr, vmmem, vmmemWSL, com.docker.backend, 'Docker Desktop', wslservice, wslrelay |
    Select-Object Name, Id,
                  @{n = 'CPU_s'; e = { [math]::Round($_.CPU, 1) } },
                  @{n = 'Hilos'; e = { $_.Threads.Count } },
                  @{n = 'RAM_MB'; e = { [math]::Round($_.WorkingSet64 / 1MB) } },
                  @{n = 'Handles'; e = { $_.HandleCount } } |
    Format-Table -AutoSize

Section "3. Quién escucha el 1433 (¿sqlservr o un proxy?)"
Get-NetTCPConnection -LocalPort 1433 -State Listen |
    ForEach-Object {
        $p = Get-Process -Id $_.OwningProcess
        [pscustomobject]@{
            Endpoint = "$($_.LocalAddress):$($_.LocalPort)"
            PID      = $_.OwningProcess
            Proceso  = $p.ProcessName
            Ruta     = $p.Path
        }
    } | Format-List

Section "4. Estado de las conexiones al 1433"
Get-NetTCPConnection -LocalPort 1433 | Group-Object State |
    Select-Object Count, Name | Sort-Object Count -Descending | Format-Table -AutoSize
"--- conexiones totales por estado (busca TimeWait / SynReceived en miles) ---"
Get-NetTCPConnection | Group-Object State |
    Select-Object Count, Name | Sort-Object Count -Descending | Format-Table -AutoSize

Section "5. Rango de puertos efímeros (agotamiento de puertos)"
netsh int ipv4 show dynamicport tcp

Section "6. Prueba TCP cruda: ¿responde el SYN?"
foreach ($i in 1..3) {
    $sw = [Diagnostics.Stopwatch]::StartNew()
    $c = $null
    try {
        $c = [System.Net.Sockets.TcpClient]::new()
        $task = $c.ConnectAsync('127.0.0.1', 1433)
        if ($task.Wait(3000)) {
            "Intento {0}: TCP OK en {1} ms  (el socket se acepta; si el login no avanza, el problema es del servidor)" -f $i, $sw.ElapsedMilliseconds
        }
        else {
            "Intento {0}: TCP SIN RESPUESTA en {1} ms  (SYN descartado: backlog lleno o instancia colgada)" -f $i, $sw.ElapsedMilliseconds
        }
    }
    catch {
        "Intento {0}: TCP FALLO en {1} ms -> {2}" -f $i, $sw.ElapsedMilliseconds, $_.Exception.InnerException.Message
    }
    finally {
        if ($c) { $c.Dispose() }
    }
    Start-Sleep -Milliseconds 1500
}

Section "7. Carga del sistema (independiente del idioma de Windows)"
Get-CimInstance Win32_PerfFormattedData_PerfOS_Processor | Where-Object { $_.Name -eq '_Total' } |
    Select-Object PercentProcessorTime, PercentPrivilegedTime, PercentInterruptTime | Format-List
Get-CimInstance Win32_PerfFormattedData_PerfOS_System |
    Select-Object ProcessorQueueLength, ContextSwitchesPerSec, Threads | Format-List
Get-CimInstance Win32_PerfFormattedData_PerfOS_Memory |
    Select-Object AvailableMBytes, PagesPerSec, PageFaultsPerSec, CommittedBytes | Format-List
Get-CimInstance Win32_PerfFormattedData_PerfDisk_PhysicalDisk | Where-Object { $_.Name -eq '_Total' } |
    Select-Object PercentDiskTime, AvgDiskQueueLength, DiskReadsPerSec, DiskWritesPerSec | Format-List
Get-CimInstance Win32_PerfFormattedData_Tcpip_TCPv4 |
    Select-Object ConnectionsEstablished, ConnectionFailures, SegmentsRetransmittedPerSec | Format-List

Section "8. Eventos de sistema (60 min): disco, red, energía, TLS"
$prov = 'disk', 'Disk', 'Ntfs', 'NDIS', 'Tcpip', 'Tcpip6', 'WHEA-Logger', 'Kernel-Power', 'Schannel',
        'Microsoft-Windows-Dhcp-Client', 'Microsoft-Windows-NetworkProfile', 'Microsoft-Windows-NDIS',
        'storahci', 'stornvme', 'volmgr', 'Microsoft-Windows-Kernel-Power'
Get-WinEvent -FilterHashtable @{ LogName = 'System'; StartTime = (Get-Date).AddMinutes(-60) } |
    Where-Object { $prov -contains $_.ProviderName } |
    Select-Object TimeCreated, Id, ProviderName, LevelDisplayName |
    Sort-Object TimeCreated | Format-Table -AutoSize

Section "9. Eventos de SQL Server en Application"
Get-WinEvent -LogName Application -MaxEvents 600 |
    Where-Object { $_.ProviderName -match 'MSSQL|SQL' } |
    Select-Object TimeCreated, Id, ProviderName, LevelDisplayName,
                  @{n = 'Msg'; e = { ($_.Message -split "`r?`n")[0] } } |
    Sort-Object TimeCreated | Format-Table -AutoSize -Wrap

Section "10. Cola del ERRORLOG de cada instancia (¿reinició?)"
Get-ChildItem 'C:\Program Files\Microsoft SQL Server' -Directory |
    ForEach-Object { Join-Path $_.FullName 'MSSQL\Log\ERRORLOG' } |
    Where-Object { Test-Path $_ } |
    ForEach-Object { "`n--- $_ ---"; Get-Content $_ -Tail 40 }

Section "11. Docker / WSL (si aplica)"
docker version --format 'Server {{.Server.Version}}' 2>$null
docker ps --format '{{.Names}} | {{.Image}} | {{.Ports}} | {{.Status}}' 2>$null
docker stats --no-stream --format '{{.Name}} CPU={{.CPUPerc}} MEM={{.MemUsage}}' 2>$null
wsl.exe -l -v 2>$null

Section "12. Energía: ¿suspensión o Modern Standby?"
powercfg /a
"--- eventos de sueño/reanudación (12 h) ---"
Get-WinEvent -FilterHashtable @{ LogName = 'System'; Id = 1, 42, 107, 131; StartTime = (Get-Date).AddHours(-12) } |
    Select-Object TimeCreated, Id, ProviderName | Sort-Object TimeCreated | Format-Table -AutoSize

Section "13. Wi-Fi / VPN activos"
Get-NetAdapter | Where-Object Status -eq 'Up' | Select-Object Name, InterfaceDescription, LinkSpeed | Format-Table -AutoSize
Get-Process -Name 'vpnui', 'vpnagent', 'Zscaler', 'zsaservice', 'Umbrella', 'openvpn', 'wireguard', 'GlobalProtect' |
    Select-Object Name, Id | Format-Table -AutoSize

Stop-Transcript | Out-Null
Write-Host "`nListo. Archivo: $log" -ForegroundColor Green
