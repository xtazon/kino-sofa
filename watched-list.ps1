# Lists what was watched on this PC, how many times, and the likes and dislikes. It only reads.
# powershell -ExecutionPolicy Bypass -File watched-list.ps1 [-Library path\library.json]
param([string]$Library = "$env:LOCALAPPDATA\KinoSofa\library.json")
[Console]::OutputEncoding = [Text.Encoding]::UTF8
$all = ([IO.File]::ReadAllText($Library) | ConvertFrom-Json).Movies
function Read-Name($m) { if ($m.Titles.lt) { $m.Titles.lt } else { $m.Titles.en } }
$rows = foreach ($m in $all | Where-Object { -not $_.SeriesId }) {
    $files = if ($m.IsSeries) { @($all | Where-Object SeriesId -eq $m.Id) } else { @($m) }
    $last = $files | Where-Object LastPlayed | Sort-Object { [datetime]$_.LastPlayed } | Select-Object -Last 1
    if (-not $last -and -not $m.Likes -and -not $m.Dislikes) { continue }
    [pscustomobject]@{
        Name = Read-Name $m
        ToTheEnd = [int]($files | ForEach-Object { @($_.WatchedAt | Where-Object { $_ }).Count } | Measure-Object -Sum).Sum
        Started = [int]($files | Measure-Object TimesStarted -Sum).Sum
        Likes = [int]$m.Likes; Dislikes = [int]$m.Dislikes
        Last = if ($last) { ([datetime]$last.LastPlayed).ToString('yyyy-MM-dd HH:mm') } else { '' }
        StoppedAt = if ($last -and $last.PositionMs) { ($(if ($m.IsSeries) { "episode $($last.Episode), " }) + "$([int]($last.PositionMs / 60000)) of $([int]($last.DurationMs / 60000)) min") } else { '' }
        Episodes = if ($m.IsSeries) { "$(@($files | Where-Object Watched).Count) of $($files.Count) seen" } else { '' }
    }
}
$rows | Sort-Object ToTheEnd, Started, Last -Descending | Format-Table -AutoSize | Out-String -Width 220