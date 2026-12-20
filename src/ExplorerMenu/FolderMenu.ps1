$ErrorActionPreference = 'Stop'
$exe = Join-Path $PSScriptRoot 'SimpleBrowser.exe'
$label = 'シンプルブラウザのフォルダエディターで開く'
$verb = 'Software\Classes\*\shell\SimpleBrowser.FolderEditor'
$command = '"{0}" --edit-in-folder "%1"' -f $exe
$user = [Microsoft.Win32.Registry]::CurrentUser

Write-Host $label
Write-Host '1  登録・登録先の更新'
Write-Host '2  このツールで追加した項目を解除'
Write-Host 'ほかのキーでキャンセル'
$choice = Read-Host '番号を入力して Enter'
if ($choice -notin '1','2') { return }
if ($user.OpenSubKey($verb) -and $user.OpenSubKey($verb).GetValue('') -ne $label) {
    throw '別の登録があるため変更しませんでした。'
}
if ($choice -eq '2') {
    $user.DeleteSubKey($verb + '\command', $false)
    $user.DeleteSubKey($verb, $false)
    Write-Host 'このツールで追加した項目は現在登録されていません。'
    return
}
if (!(Test-Path -LiteralPath $exe -PathType Leaf)) { throw '同じフォルダに SimpleBrowser.exe がありません。' }
$legacy = [Microsoft.Win32.Registry]::ClassesRoot.OpenSubKey('*\shell\LocalEditor\command')
if ($legacy -and $legacy.GetValue('') -eq $command) {
    Write-Host 'すでに既存の Local Editor 項目からこのフォルダエディターを開けます。'
    return
}
$key = $user.CreateSubKey($verb)
try {
    $key.SetValue('', $label)
    $key.SetValue('Icon', ('"{0}",0' -f $exe))
    $key.SetValue('MultiSelectModel', 'Single')
    $action = $key.CreateSubKey('command')
    try { $action.SetValue('', $command) } finally { $action.Dispose() }
} finally { $key.Dispose() }
Write-Host '登録しました。ファイルを右クリックして確認してください。' -ForegroundColor Green
Write-Host $exe
