param(
    [string]$MdbPath = "C:\Program Files (x86)\Attendance Management System\AttendanceTracker11.9\attendance_db.mdb",
    [string]$CacheDir = "$PSScriptRoot\cache"
)

$ErrorActionPreference = "Stop"
if (!(Test-Path $CacheDir)) { New-Item -ItemType Directory -Path $CacheDir -Force | Out-Null }

$copyPath = Join-Path $CacheDir "attendance_live.mdb"
if (!(Test-Path $MdbPath)) {
    Write-Output (@{ ok = $false; error = "Realtime database not found: $MdbPath" } | ConvertTo-Json -Compress)
    exit 0
}

Copy-Item -Path $MdbPath -Destination $copyPath -Force

$connStr = "Provider=Microsoft.Jet.OLEDB.4.0;Data Source=$copyPath;Jet OLEDB:Database Password=attendance@123"
$conn = New-Object System.Data.OleDb.OleDbConnection($connStr)
$conn.Open()

function Get-Rows($sql) {
    $da = New-Object System.Data.OleDb.OleDbDataAdapter($sql, $conn)
    $dt = New-Object System.Data.DataTable
    [void]$da.Fill($dt)
    $list = @()
    foreach ($row in $dt.Rows) {
        $obj = @{}
        foreach ($col in $dt.Columns) {
            $val = $row[$col.ColumnName]
            if ($val -is [System.DBNull] -or $null -eq $val) {
                $obj[$col.ColumnName] = ""
            } elseif ($val -is [DateTime]) {
                $obj[$col.ColumnName] = $val.ToString("yyyy-MM-dd HH:mm:ss")
            } else {
                $obj[$col.ColumnName] = $val.ToString().Trim()
            }
        }
        $list += $obj
    }
    return $list
}

$employees = Get-Rows "SELECT Empid, EmpName, EmpCode, CardNo, Dept_Names, Desig_names, CompanyNames, Branch_Names, PhoneNo, active FROM Mst_Employee ORDER BY Empid"
$machines1 = Get-Rows "SELECT MachineNo, MachineType, IPAddress, PortNo, CardLength FROM Machines"
$machines2 = Get-Rows "SELECT MachineId, MachineNo, MachineType, MachineIp, Port, pwd, In_out, In_out1, DeviceKey FROM mst_machineType1"
$punches = Get-Rows "SELECT Tran_MachineRawPunchId, CardNo, PunchDatetime, ISManual, PayCode, MachineNo, inout, DeviceIp_SRNo FROM Tran_MachineRawPunch ORDER BY PunchDatetime DESC"

$conn.Close()

$out = @{
    ok = $true
    syncedAt = (Get-Date).ToString("yyyy-MM-dd HH:mm:ss")
    employees = $employees
    machines = $machines1
    machineDetails = $machines2
    punches = $punches
}

$out | ConvertTo-Json -Depth 5 -Compress
