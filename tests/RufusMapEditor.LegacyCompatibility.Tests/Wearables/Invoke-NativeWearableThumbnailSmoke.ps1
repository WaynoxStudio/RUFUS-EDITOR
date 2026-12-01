param(
    [string]$ClipsRoot = 'C:/Users/rubez/Desktop/RufusRetro/cliente/resources/app/retroclient/clips',
    [string]$PlayerExe,
    [string]$Output,
    [ValidateRange(1,90)][int]$MaximumSeconds=60,
    [switch]$RunNative
)
$ErrorActionPreference = 'Stop'
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../..'))
$bin = Join-Path $repo 'tests/RufusMapEditor.LegacyCompatibility.Tests/bin/Debug/net10.0'
[void][Reflection.Assembly]::LoadFrom((Join-Path $bin 'RufusMapEditor.LegacyCompatibility.dll'))
[void][Reflection.Assembly]::LoadFrom((Join-Path $bin 'SkiaSharp.dll'))
$native = Join-Path $bin 'runtimes/win-x64/native/libSkiaSharp.dll'
if(Test-Path -LiteralPath $native){[void][Runtime.InteropServices.NativeLibrary]::Load($native)}
$engine=[RufusMapEditor.LegacyCompatibility.Wearables.NativeWearablePreviewSession].Assembly.GetManifestResourceStream('NativeWearablePreview.action')
$engineMemory=[IO.MemoryStream]::new()
try{$engine.CopyTo($engineMemory);$engineSHA=[RufusMapEditor.LegacyCompatibility.Wearables.WearableSwfDocument]::Hash($engineMemory.ToArray())}finally{$engine.Dispose();$engineMemory.Dispose()}
$sourceEngineSHA=(Get-FileHash (Join-Path $repo 'tools/WearablePreview/assets/NativeWearablePreview.action')).Hash
if($engineSHA -ine $sourceEngineSHA){throw 'Embedded native engine differs from current source; rebuild before native QA.'}
$assets = [Collections.Generic.List[object]]::new()
foreach($sample in @(@('a1.swf','16_1'),@('a2.swf','17_1'),@('a3.swf','18_1'),@('frigost_equipment_20261128.swf','auto'))){
    $relative = 'sprites/accessories/'+$sample[0]
    $full = Join-Path $ClipsRoot $relative
    $doc = [RufusMapEditor.LegacyCompatibility.Wearables.WearableSwfDocument]::Read([IO.File]::ReadAllBytes($full))
    $name = $sample[1]
    if($name -eq 'auto'){$name = @($doc.Exports.Keys | Where-Object {$_ -match '^17_'})[0]}
    $identity = [RufusMapEditor.LegacyCompatibility.Wearables.WearableAssetIdentity]::new($relative,$doc.Sha256,$name,$full)
    $asset = [RufusMapEditor.LegacyCompatibility.Wearables.WearableAsset]::new($identity,$doc.Exports[$name],[string[]]@())
    $assets.Add($asset)
}
if(-not $RunNative){[pscustomobject]@{prepared=$true;nativeStarted=$false;exports=@($assets | ForEach-Object {$_.Identity.ExportName});assemblySHA=(Get-FileHash (Join-Path $bin 'RufusMapEditor.LegacyCompatibility.dll')).Hash;engineSHA=$engineSHA} | ConvertTo-Json -Depth 5; exit 0}
if(-not $PlayerExe -or -not (Test-Path -LiteralPath $PlayerExe)){throw 'A real private projector is required.'}
if(-not $Output -or (Test-Path -LiteralPath $Output)){throw 'A NEW output location is required; preserve previous QA.'}
[void][IO.Directory]::CreateDirectory([IO.Path]::GetFullPath($Output))
Add-Type -TypeDefinition 'using System; using System.Runtime.InteropServices; public static class ThumbnailSmokePid { [DllImport("kernel32.dll")] public static extern uint GetProcessId(IntPtr h); }'
$service = [RufusMapEditor.LegacyCompatibility.Wearables.NativeWearableThumbnailService]::new($ClipsRoot,$PlayerExe,$null)
$deadline=[Threading.CancellationTokenSource]::new([TimeSpan]::FromSeconds($MaximumSeconds))
$rows = [Collections.Generic.List[object]]::new(); $owned = $null; $firstAnchor = $null
$report = [ordered]@{passed=$false;nativeStarted=$null;ownProjectorExited=$null;rows=$rows;engineSHA=$engineSHA;assemblySHA=(Get-FileHash (Join-Path $bin 'RufusMapEditor.LegacyCompatibility.dll')).Hash;serviceSourceSHA=(Get-FileHash (Join-Path $repo 'src/RufusMapEditor.LegacyCompatibility/Wearables/NativeWearableThumbnailService.cs')).Hash}
$timer = [Diagnostics.Stopwatch]::StartNew()
try {
    foreach($asset in $assets){
        $cardTimer=[Diagnostics.Stopwatch]::StartNew()
        $result=$service.RenderDetailedAsync($asset,128,$deadline.Token,$null).GetAwaiter().GetResult()
        if(-not $result.Success){throw ($asset.Identity.ExportName+': '+$result.Diagnostic)}
        $flags=[Reflection.BindingFlags]'Instance,NonPublic'
        $session=$service.GetType().GetField('_session',$flags).GetValue($service)
        if($null -eq $owned -and $null -ne $session){
            $handle=$session.GetType().GetField('process',$flags).GetValue($session)
            $pidValue=[ThumbnailSmokePid]::GetProcessId($handle)
            $owned=[Diagnostics.Process]::GetProcessById($pidValue)
            $report.ownedProjectorPID=$pidValue; $report.nativeStarted=$true
        }
        $path=Join-Path $Output ($asset.Identity.ExportName+'.png')
        [IO.File]::WriteAllBytes($path,$result.Png)
        $nativeCapture=$service.GetType().GetField('_capture',$flags).GetValue($service)
        if($null -eq $firstAnchor){$firstAnchor=$nativeCapture.GetType().GetProperty('Fields').GetValue($nativeCapture)}
        $frame=$nativeCapture.GetType().GetProperty('Frame').GetValue($nativeCapture)
        $info=[SkiaSharp.SKImageInfo]::new($frame.Width,$frame.Height,[SkiaSharp.SKColorType]::Bgra8888,[SkiaSharp.SKAlphaType]::Unpremul)
        $bitmap=[SkiaSharp.SKBitmap]::new($info)
        try{
            [Runtime.InteropServices.Marshal]::Copy($frame.Bgra,0,$bitmap.GetPixels(),$frame.Bgra.Length)
            $image=[SkiaSharp.SKImage]::FromBitmap($bitmap)
            try{$encoded=$image.Encode([SkiaSharp.SKEncodedImageFormat]::Png,100);try{[IO.File]::WriteAllBytes((Join-Path $Output ($asset.Identity.ExportName+'-native512.png')),$encoded.ToArray())}finally{$encoded.Dispose()}}finally{$image.Dispose()}
        }finally{$bitmap.Dispose()}
        $rows.Add([pscustomobject]@{export=$asset.Identity.ExportName;characterId=$asset.CharacterId;sourceSHA=$asset.Identity.BankSha256;pngSHA=(Get-FileHash $path).Hash;elapsedMs=$cardTimer.ElapsedMilliseconds;sourceUnchanged=((Get-FileHash $asset.Identity.SourceFilePath).Hash -ieq $asset.Identity.BankSha256)})
    }
    $asset=$assets[0];$before=$service.RenderAsync($asset,128,$deadline.Token,$null).GetAwaiter().GetResult()
    $report.cacheHitSHA=[RufusMapEditor.LegacyCompatibility.Wearables.WearableSwfDocument]::Hash($before)
    if($report.cacheHitSHA -ine $rows[0].pngSHA){throw 'Cached card changed.'}
    $rule=[RufusMapEditor.LegacyCompatibility.Wearables.WearableAnchorRule]::new()
    $rule.BodyGfx=10; $rule.BodySha256=(Get-FileHash (Join-Path $ClipsRoot 'sprites/10.swf')).Hash
    $rule.Animation='static'; $rule.Direction='2'; $rule.RealSourceAnchor=$firstAnchor['anchor1_sourcePath']
    $rule.NativeAnchorMatrix=[double[]]@($firstAnchor['anchor1_a'],$firstAnchor['anchor1_b'],$firstAnchor['anchor1_c'],$firstAnchor['anchor1_d'],$firstAnchor['anchor1_tx'],$firstAnchor['anchor1_ty'])
    $rule.AdjustmentMatrix=[double[]]@(1,0,0,1,5,0)
    $adjusted=$service.RenderAsync($asset,128,$deadline.Token,$rule).GetAwaiter().GetResult()
    if($null -eq $adjusted){throw $service.LastDiagnostic}
    $report.adjustedSHA=[RufusMapEditor.LegacyCompatibility.Wearables.WearableSwfDocument]::Hash($adjusted)
    if($report.adjustedSHA -eq $report.cacheHitSHA){throw 'Saved local translation did not change equipped card.'}
    [IO.File]::WriteAllBytes((Join-Path $Output '16_1-adjusted.png'),$adjusted)
    $report.passed=$true
}catch{$report.error=$_.Exception.Message}
finally{
    $report.diagnostics=$service.GetDiagnostics()
    $report.nativeStarted=$service.NativeStarted
    $report.ownedProjectorPID=$service.LastOwnedProjectorId
    # Preserve the actual last decoded raster even if no matching card passed.
    $flags=[Reflection.BindingFlags]'Instance,NonPublic'
    $lastCapture=$service.GetType().GetField('_capture',$flags).GetValue($service)
    if($null -ne $lastCapture){
        $lastFrame=$lastCapture.GetType().GetProperty('Frame').GetValue($lastCapture)
        [IO.File]::WriteAllBytes((Join-Path $Output 'LAST_NATIVE_BGRA.bin'),$lastFrame.Bgra)
        $report.lastRaster=[ordered]@{width=$lastFrame.Width;height=$lastFrame.Height;bgraSHA=[RufusMapEditor.LegacyCompatibility.Wearables.WearableSwfDocument]::Hash($lastFrame.Bgra)}
    }else{$report.lastRaster=$null}
    $service.Dispose()
    $deadline.Dispose()
    if($null -eq $owned -and $service.LastOwnedProjectorId -ne 0){try{$owned=[Diagnostics.Process]::GetProcessById($service.LastOwnedProjectorId)}catch [ArgumentException]{$report.ownProjectorExited=$true}}
    if($null -ne $owned){$report.ownProjectorExited=$owned.WaitForExit(3000);$owned.Dispose()}
    if(-not $service.NativeStarted){$report.ownProjectorExited=$null}
    if(-not $report.ownProjectorExited){$report.passed=$false}
    $report.elapsedMs=$timer.ElapsedMilliseconds
    $report | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath (Join-Path $Output 'REPORT.json') -Encoding utf8
}
$report | ConvertTo-Json -Depth 8
if(-not $report.passed){exit 1}
