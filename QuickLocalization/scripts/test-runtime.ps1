#requires -Version 7.3
param(
    [string]$WrathInstallDir = "D:\SteamLibrary\steamapps\common\Pathfinder Second Adventure",
    [string]$Configuration = "Release"
)

$ErrorActionPreference = "Stop"
$root = Split-Path -Parent $PSScriptRoot
$managed = Join-Path $WrathInstallDir "Wrath_Data\Managed"
foreach ($name in @('UnityEngine.CoreModule','UnityEngine.IMGUIModule','UnityEngine','UnityModManager\0Harmony','UnityModManager\UnityModManager','Owlcat.Runtime.Core','Assembly-CSharp')) {
    [void][Reflection.Assembly]::LoadFrom("$managed\$name.dll")
}
[void][Reflection.Assembly]::LoadFrom("$root\bin\$Configuration\QuickLocalization.dll")

function Assert-Equal($actual, $expected, $message) {
    if ($actual -cne $expected) { throw "$message (expected '$expected', got '$actual')" }
}

function Wait-CaptureIO {
    $tracker = [QuickLocalization.RuntimeStringTracker]
    $flags = [Reflection.BindingFlags]'NonPublic,Static'
    [void]$tracker.GetProperty('HistoryLoaded', $flags).GetValue($null).GetAwaiter().GetResult()
    $flushing = $tracker.GetField('_isFlushing', $flags)
    $timer = [Diagnostics.Stopwatch]::StartNew()
    while ($flushing.GetValue($null) -ne 0) {
        if ($timer.Elapsed.TotalSeconds -gt 10) { throw 'Timed out waiting for capture writes' }
        Start-Sleep -Milliseconds 10
    }
}

# 在独立进程的内存语言包中测试，不初始化 Unity，不修改游戏文件。
$temp = [IO.Directory]::CreateTempSubdirectory("QL-test-").FullName
try {
    $pack = [Kingmaker.Localization.LocalizationPack]::new()
    $pack.Locale = 'zhCN'
    $pack.PutString('keep', 'Original')
    $pack.PutString('replace', 'Original')
    [Kingmaker.Localization.LocalizationManager]::CurrentPack = $pack
    [QuickLocalization.Main]::Settings = [QuickLocalization.QuickLocalizationSettings]::new()
    [QuickLocalization.Main]::Enabled = $true
    [QuickLocalization.Main]::AllModDirectory = Join-Path $WrathInstallDir 'Mods'
    [QuickLocalization.Main]::ModLocalizationDirectory = [IO.Directory]::CreateDirectory("$temp\standard").FullName
    $sample = Join-Path $temp 'standard\test.json'
    Set-Content -LiteralPath $sample -Value '[{"Key":"keep","enGB":"Fallback","zhCN":"  "},{"Key":"replace","zhCN":"译文"},{"Key":"add","zhCN":"新增"},{"Key":"replace","zhCN":""}]'
    [QuickLocalization.Main]::Reload()
    Assert-Equal $pack.GetText('keep') 'Original' 'Empty translations must preserve the original'
    Assert-Equal $pack.GetText('replace') '译文' 'A blank duplicate must not shadow a translation'
    Assert-Equal $pack.GetText('add') '新增' 'New key'
    $pack.PutString('replace', 'Late write')
    $postfix = [QuickLocalization.Main].GetNestedType('LocalizationPackPutStringPatch','NonPublic').GetMethod('Postfix',[Reflection.BindingFlags]'NonPublic, Static')
    $postfix.Invoke($null, @($pack, 'replace'))
    Assert-Equal $pack.GetText('replace') '译文' 'Late PutString'
    [QuickLocalization.Main]::Reload($false)
    Set-Content -LiteralPath $sample -Value '[]'
    [QuickLocalization.Main]::Reload()
    Assert-Equal $pack.GetText('replace') 'Late write' 'Reload restores the latest original'
    Assert-Equal $pack.GetText('add', $false) '' 'Reload removes obsolete translations'
    $flags = [Reflection.BindingFlags]'NonPublic,Public,Instance'
    $strings = $pack.GetType().GetField('m_Strings', $flags).GetValue($pack)
    $original = $strings['replace']
    $offset = $original.GetType().GetField('Offset', $flags)
    $offset.SetValue($original, [uint32]203)
    $strings['offset'] = $original
    Set-Content $sample '[{"Key":"offset","zhCN":"覆盖"},{"Key":"late","zhCN":"保留"}]'
    [QuickLocalization.Main]::Reload()
    Assert-Equal $pack.GetText('offset') '覆盖' 'Overlay on a binary entry'
    $late = [Kingmaker.Localization.LocalizationPack]::new()
    $late.Locale = 'zhCN'
    $late.PutString('late', 'Later pack')
    $pack.AddStrings($late)
    $postfix = [QuickLocalization.Main].GetNestedType('LocalizationPackAddStringsPatch','NonPublic').GetMethod('Postfix',[Reflection.BindingFlags]'NonPublic, Static')
    $postfix.Invoke($null, @($pack, $late))
    Assert-Equal $pack.GetText('late') '保留' 'Late AddStrings'
    $next = [Kingmaker.Localization.LocalizationPack]::new()
    $next.Locale = 'zhCN'
    [Kingmaker.Localization.LocalizationManager]::CurrentPack = $next
    [QuickLocalization.Main]::Reload($false)
    Assert-Equal $next.GetText('late') '保留' 'Cache applied to replacement pack'
    Assert-Equal $pack.GetText('late') 'Later pack' 'Previous pack restored'
    Assert-Equal $offset.GetValue($strings['offset']) 203 'Binary offset restored'
    [Kingmaker.Localization.LocalizationManager]::CurrentPack = $pack
    $pack.Locale = 'frFR'
    Set-Content -LiteralPath $sample -Value '[{"Key":"replace","enGB":"Reference","zhCN":"译文"}]'
    [QuickLocalization.Main]::Reload()
    Assert-Equal $pack.GetText('replace') 'Late write' 'Do not substitute English for a missing locale'
    $pack.Locale = 'zhCN'
    [QuickLocalization.Main]::TTTLocalizationDirectory = [IO.Directory]::CreateDirectory("$temp\ttt-sample").FullName
    Set-Content "$temp\ttt-sample\test.json" '{"LocalizedStrings":[{"Key":"replace","SimpleName":"shared","zhCN":"甲"},{"Key":"second","SimpleName":"shared","zhCN":"乙"}]}'
    [QuickLocalization.Main]::Reload()
    Assert-Equal $pack.GetText('second') '乙' 'TTT distinct keys with shared name'
    Assert-Equal $pack.GetText('replace') '甲' 'TTT applied after standard'
    $custom = [IO.Directory]::CreateDirectory("$temp\Custom").FullName
    Set-Content "$custom\mine.json" '[{"Key":"replace","zhCN":"自定义"},{"Key":"second","zhCN":" "}]'
    [QuickLocalization.Main]::CustomLocalizationDirectory = $custom
    [QuickLocalization.Main]::Reload()
    Assert-Equal $pack.GetText('replace') '自定义' 'Personal override applied last'
    Assert-Equal $pack.GetText('second') '乙' 'Empty override preserves TTT'
    Assert-Equal ([QuickLocalization.Main]::LoadedSourcesByKey['replace']) "$custom\mine.json" 'Show winning file'
    Set-Content $sample '[{"Key":"shared","enGB":"Rogue","zhCN":"游荡者"}]'
    Set-Content "$temp\standard\z.json" '[{"Key":"shared","enGB":"Fighter","zhCN":"战士"}]'
    $pack.PutString('shared', 'Rogue')
    [QuickLocalization.Main]::Reload()
    Assert-Equal $pack.GetText('shared') '游荡者' 'Same key across mods selects matching English text'
    $pack.PutString('shared', 'Fighter')
    $put = [QuickLocalization.Main].GetNestedType('LocalizationPackPutStringPatch','NonPublic').GetMethod('Postfix',[Reflection.BindingFlags]'NonPublic, Static')
    $put.Invoke($null, @($pack, 'shared'))
    Assert-Equal $pack.GetText('shared') '战士' 'Late collision uses new source'
    Set-Content "$custom\mine.json" '[{"Key":"shared","zhCN":"自定义"}]'
    [QuickLocalization.Main]::Reload()
    Assert-Equal $pack.GetText('shared') '自定义' 'Custom files always win'
    [QuickLocalization.Main]::CustomLocalizationDirectory = $null
    $history = Join-Path $temp 'Feedback'
    [void][IO.Directory]::CreateDirectory($history)
    $live = Join-Path $history 'live_capture.json'
    Set-Content -LiteralPath $live -Value '[{"Key":"saved","SourceText":"History"}]'
    [QuickLocalization.RuntimeStringTracker]::Initialize($temp, $false)
    [QuickLocalization.RuntimeStringTracker]::FlushIfDirtyAsync($true)
    Wait-CaptureIO
    Assert-Equal ((Get-Content -Raw $live | ConvertFrom-Json).Key) 'saved' 'Saving when recording is off preserves history'
    Assert-Equal ([QuickLocalization.RuntimeStringTracker]::CapturedCount) 1 'History visible with recording off'
    [QuickLocalization.RuntimeStringTracker]::SetRecordingEnabled($true)
    [QuickLocalization.RuntimeStringTracker]::UpdateCurrentLocale('zhCN')
    [QuickLocalization.RuntimeStringTracker]::OnGetTextPostfix($pack, 'new', 'English words')
    [QuickLocalization.RuntimeStringTracker]::OnGetTextPostfix($pack, 'neutral', 'Former label')
    $pack.PutString('saved', 'Current name')
    $pack.PutString('new', 'Updated text')
    $pack.PutString('neutral', '+2')
    $prepare = [QuickLocalization.ModLocalizationAuditor].GetMethod('PrepareAuditContext', [Reflection.BindingFlags]'Static,NonPublic')
    $targets = [Activator]::CreateInstance($prepare.GetParameters()[0].ParameterType)
    $target = [Activator]::CreateInstance($targets.GetType().GetGenericArguments()[0])
    $target.Descriptor = [QuickLocalization.Core.InstalledModDescriptor]@{ Id = 'Demo' }
    $target.DirectoryPath = [IO.Directory]::CreateDirectory("$temp\Demo").FullName
    Set-Content "$temp\Demo\LocalizedStrings.json" '[{"Key":"saved","enGB":"Source name"}]'
    $targets.Add($target)
    $ctx = $prepare.Invoke($null, @($targets, $true))
    $active = [QuickLocalization.ModLocalizationAuditor]::QueryActiveTextsOnMainThread([string[]]@('saved', 'new', 'neutral'))
    $report = [QuickLocalization.ModLocalizationAuditor]::FinalizeAudit($ctx, $active, $null)
    Assert-Equal $report.Items[0].SampleUntranslated[0].SourceText 'Current name' 'Current English text wins'
    Assert-Equal $report.UnattributedCaptured.Count 1 'Skip already attributed and neutral keys'
    Assert-Equal $report.UnattributedCaptured[0].SourceText 'Updated text' 'Refresh unattributed text'
    Assert-Equal $report.Items[0].RuntimeCapturedCount 1 'Recognize a previously unattributed key'
    Assert-Equal ([QuickLocalization.RuntimeStringTracker]::GetCapturedSnapshot() | Where-Object Key -eq 'new').SourceText 'English words' 'Keep history intact'
    [QuickLocalization.RuntimeStringTracker]::FlushIfDirtyAsync($true)
    [QuickLocalization.RuntimeStringTracker]::ClearCaptures()
    Wait-CaptureIO
    Assert-Equal (Test-Path -LiteralPath $live) $false 'Clear wins over pending writes'
    Assert-Equal ([QuickLocalization.RuntimeStringTracker]::CapturedCount) 0 'No records after clear'
    Set-Content -LiteralPath $live -Value '[broken'
    [QuickLocalization.RuntimeStringTracker]::LoadPersistedCapturesAsync()
    Wait-CaptureIO
    [QuickLocalization.RuntimeStringTracker]::OnGetTextPostfix($pack, 'afterError', 'English words')
    [QuickLocalization.RuntimeStringTracker]::FlushIfDirtyAsync($true)
    Wait-CaptureIO
    Assert-Equal (Get-Content "$history\*.bak") '[broken' 'Damaged capture history retained'
    Assert-Equal ((Get-Content -Raw $live | ConvertFrom-Json).Key) 'afterError' 'Recording recovered'
    [QuickLocalization.RuntimeStringTracker]::ClearCaptures()

    $packs = Join-Path (Split-Path -Parent $root) 'QuickLocalization用汉化文本'
    [QuickLocalization.Main]::ModLocalizationDirectory = Join-Path $packs 'Localization'
    [QuickLocalization.Main]::TTTLocalizationDirectory = Join-Path $packs 'TTTLocalization'
    [QuickLocalization.Main]::Reload()
    foreach ($errorItem in [QuickLocalization.Main]::Exceptions) { Write-Host $errorItem.InnerException }
    Assert-Equal ([QuickLocalization.Main]::Exceptions.Count) 0 'Repository translation errors'
    Assert-Equal ([QuickLocalization.Main]::SuccessLoadCount + [QuickLocalization.Main]::SkippedMissingModCount) ([QuickLocalization.Main]::AllTextCount) 'Unaccounted files'
    $menuKey = 'UMM/TabletopTweaks-Base/Fixes'
    Assert-Equal ([QuickLocalization.Main]::LoadedTextsByKey[$menuKey]) '规则修复' 'UMM sidecar loaded'
    Assert-Equal $pack.GetText($menuKey, $false) '' 'Menu text stays outside the game localization pack'
    Assert-Equal ([QuickLocalization.Main]::LoadedTextsByKey['UMM/LevelableAivu/Settings']) '设置' 'ModKit menu loaded'
    # ModMenu 2.0.14 spells Proceed with a Cyrillic letter.
    Assert-Equal $pack.GetText("ModsMenu.SaveSlotModRecordView.ButtonPro$([char]0x441)eed", $false) '继续' 'ModMenu proceed button'
    Assert-Equal ($pack.GetText('ModsMenu.SaveSlotModRecordView.WithOtherMods', $false) -f 6,3,2,1) '此存档记录了6个模组，其中3个已启用，2个缺失或已停用，1个类型未知。' 'ModMenu save counts'
    $count = [QuickLocalization.Main]::LoadedTextsByKey.Count
    if ($count -lt 9000) { throw "Unexpectedly few translations ($count)" }
    Write-Host "Loaded $count keys. Missing TTT targets skipped:" ([QuickLocalization.Main]::SkippedMissingModCount)
    $injected = [QuickLocalization.Main]::LoadedTextsByKey.Keys | Select-Object -First 1
    [QuickLocalization.Main]::OnToggle($null, $false) | Out-Null
    Assert-Equal $pack.GetText($injected, $false) '' 'Disable removes injected keys'
    Assert-Equal $pack.GetText('replace') 'Late write' 'Disabled overlay'

    # 内存镜像返回真实 HTTP 响应对象，整个测试不连接外网。
    Add-Type -TypeDefinition @'
using System;
using System.Net.Http;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
public class PackMirror : HttpMessageHandler
{
    public string Manifest;
    public byte[] Payload;
    public bool Broken;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
    {
        var uri = request.RequestUri;
        bool stale = uri.Host == "first.invalid" || Broken;
        byte[] bytes = uri.AbsolutePath.EndsWith("info.json")
            ? Encoding.UTF8.GetBytes(uri.Host == "first.invalid" ? "{}" : Manifest)
            : stale && uri.AbsolutePath.EndsWith("b.json") ? Encoding.UTF8.GetBytes("[]") : Payload;
        return Task.FromResult(new HttpResponseMessage { Content = new ByteArrayContent(bytes) });
    }
}
'@
    Set-Content -LiteralPath "$temp\config.json" -Value '{"baseUrls":["https://first.invalid","https://second.invalid"]}'
    $info = [UnityModManagerNet.UnityModManager+ModInfo]::new()
    $info.Id = 'QuickLocalization'
    $info.Version = '1.5.0'
    $entry = [UnityModManagerNet.UnityModManager+ModEntry]::new($info, $temp)
    [QuickLocalization.Main]::ModEntry = $entry
    $audit = [QuickLocalization.Core.ModAuditReportItem]::new()
    $audit.Mod.Id = 'Template'
    foreach ($index in 1..55) {
        $audit.SampleUntranslated.Add([QuickLocalization.Core.CapturedUntranslatedEntry]@{ Key = "item$index"; SourceText = "Example $index" })
    }
    [QuickLocalization.Main]::ExportSingleModTemplate($audit)
    [QuickLocalization.Main]::ExportSingleModTemplate($audit)
    Assert-Equal (Get-ChildItem "$history\Template*.json").Count 2 'Existing template preserved'
    Assert-Equal (Get-Content "$history\Template_untranslated.json" -Raw | ConvertFrom-Json).Count 55 'Complete template'
    $scanner = [QuickLocalization.LocalizationScanner]::new($entry)
    $scanner.Logger = $null
    $mirror = [PackMirror]::new()
    $field = $scanner.GetType().GetField('_httpClient', [Reflection.BindingFlags]'Instance,NonPublic')
    $field.GetValue($scanner).Dispose()
    $field.SetValue($scanner, [Net.Http.HttpClient]::new($mirror))
    $mirror.Payload = [Text.Encoding]::UTF8.GetBytes(([char]0xfeff + '[{"Key":"k","zhCN":"译文"}]'))
    $hash = [QuickLocalization.Core.UrlBuilder]::ComputeSha256Hex($mirror.Payload)
    $mirror.Manifest = "{LocalizationList:[{target:'Demo',files:['a.json','b.json'],fileHashes:{'a.json':'$hash','b.json':'$hash'}}]}"
    $local = Join-Path $temp 'Localization'
    $ttt = Join-Path $temp 'TTTLocalization'
    $folder = [IO.Directory]::CreateDirectory("$local\Demo").FullName
    Set-Content "$folder\a.json" 'personal'
    Set-Content "$folder\extra.json" 'extra'
    $scan = $scanner.ScanAndCheckUpdatesAsync($local, $ttt).GetAwaiter().GetResult()
    Assert-Equal $scan.ActiveBaseUrl 'https://second.invalid' 'Broken manifest fallback'
    $item = $scan.AllDirectories[0]
    Assert-Equal $item.HasLocalChanges $true 'Local changes detected'
    Assert-Equal $scanner.SyncDirectoryAsync($item, $local, $false).GetAwaiter().GetResult() $false 'Unconfirmed update blocked'
    $mirror.Broken = $true
    Assert-Equal $scanner.SyncDirectoryAsync($item, $local, $true).GetAwaiter().GetResult() $false 'Bad checksum blocked'
    Assert-Equal (Get-Content "$folder\a.json") 'personal' 'No partial update'
    $mirror.Broken = $false
    Assert-Equal $scanner.SyncDirectoryAsync($item, $local, $true).GetAwaiter().GetResult() $true 'Confirmed update'
    Assert-Equal (Get-Content "$folder\extra.json") 'extra' 'Untracked file retained'
    Assert-Equal (Get-Content "$folder\*.bak") 'personal' 'Backup created'
    $scan = $scanner.RefreshLocalAgainstCachedRemoteAsync($local, $ttt).GetAwaiter().GetResult()
    Assert-Equal $scan.AllDirectories[0].Status 'Latest' 'Hashes survive save and refresh'
    $scanner.Dispose()
    Write-Host 'Sync and recording checks passed.'
} finally {
    if ([IO.Path]::GetDirectoryName($temp) -eq [IO.Path]::TrimEndingDirectorySeparator([IO.Path]::GetTempPath()) -and [IO.Path]::GetFileName($temp).StartsWith('QL-test-')) {
        Remove-Item -LiteralPath $temp -Recurse -Force
    }
}
