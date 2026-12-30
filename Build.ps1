$ErrorActionPreference = 'Stop'
Push-Location -LiteralPath $PSScriptRoot
try {
    $framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
    $compiler = Join-Path $framework 'csc.exe'
    foreach ($name in 'csc.exe','netstandard.dll','WPF\WindowsBase.dll') {
        if (!(Test-Path -LiteralPath (Join-Path $framework $name))) {
            throw 'This build requires 64-bit Windows with .NET Framework 4.8.'
        }
    }

    function Invoke-ProjectCompiler([string[]]$Options) {
        & $compiler /nologo /codepage:65001 /optimize+ /platform:x64 @Options
        if ($LASTEXITCODE -ne 0) { throw 'Compilation failed.' }
    }

    $work = 'build'
    $excel = "$work\ExcelEditor"
    New-Item -ItemType Directory -Path $excel -Force | Out-Null
    Copy-Item lib\WebView2\* $work -Force
    Copy-Item lib\ExcelEditor\* $excel -Force
    $config = [IO.File]::ReadAllText((Resolve-Path lib\ExcelEditor\ExcelEditor.exe.config))
    $config = $config.Replace('</assemblyBinding>', '<probing privatePath="ExcelEditor"/></assemblyBinding>')
    [IO.File]::WriteAllText((Join-Path $PWD "$work\SimpleBrowser.exe.config"), $config)
    $app = @('/target:winexe','/win32icon:assets\SimpleBrowser.ico','/win32manifest:assets\SimpleBrowser.manifest')

    Write-Host '[1/3] SimpleBrowser'
    $browser = @('/reference:System.Security.dll','/reference:System.Runtime.Serialization.dll','/reference:System.IO.Compression.dll',
        '/resource:lib\PdfMarker.zip,marker.zip',
        '/resource:src\PdfMarker\index.html,marker.html',
        '/resource:src\PdfMarker\marker.js,marker.js',
        '/reference:System.Web.Extensions.dll', "/reference:$framework\Microsoft.VisualBasic.dll",
        '/resource:lib\Ace\ace-bundle.js,ace.js',
        '/resource:src\FolderEditor\index.html,folder.html',
        '/resource:src\FolderEditor\editor.js,editor.js',
        '/resource:assets\PdfTab.png,PdfTab.png',
        '/resource:assets\SimpleBrowser.ico,SimpleBrowser.ico',
        "/reference:$work\Microsoft.Web.WebView2.Core.dll",
        "/reference:$work\Microsoft.Web.WebView2.WinForms.dll",
        "/out:$work\SimpleBrowser.exe")
    $sources = @(Get-ChildItem src\Browser\*.cs -File | Sort-Object Name | ForEach-Object { $_.FullName })
    Invoke-ProjectCompiler ($app + $browser + $sources)
    Invoke-ProjectCompiler @('/target:winexe','/win32icon:assets\SimpleBrowserPDF.ico',
        "/out:$work\SimpleBrowserPDF.exe",'src\Pdf\SimpleBrowserPDF.cs')
    Invoke-ProjectCompiler @('/target:winexe','/define:TEXT_EDITOR','/win32icon:assets\SimpleBrowserText.ico',
        "/out:$work\SimpleBrowserText.exe",'src\Pdf\SimpleBrowserPDF.cs')

    Write-Host '[2/3] ExcelEditor'
    $common = @('/nowarn:1685','/reference:netstandard.dll',
        "/reference:$framework\WPF\WindowsBase.dll",
        "/reference:$excel\ClosedXML.dll",
        "/reference:$excel\DocumentFormat.OpenXml.dll",
        "/reference:$excel\DocumentFormat.OpenXml.Framework.dll")
    $editorSource = 'src\ExcelEditor\ExcelEditor.cs'
    Invoke-ProjectCompiler ($app + $common + "/out:$excel\ExcelEditor.exe" + $editorSource)

    Write-Host '[3/3] Workbook tests'
    Copy-Item "$excel\ExcelEditor.exe.config" "$excel\ExcelTests.exe.config" -Force
    Invoke-ProjectCompiler ($common + @('/target:exe','/main:ExcelTests',"/out:$excel\ExcelTests.exe",$editorSource,'tests\ExcelTests.cs'))
    & ".\$excel\ExcelTests.exe"
    if ($LASTEXITCODE -ne 0) { throw 'Workbook tests failed.' }

    New-Item -ItemType Directory -Force -Path bin\ExcelEditor | Out-Null
    Copy-Item lib\WebView2\* bin -Force
    Copy-Item src\ExplorerMenu\* bin -Force
    Copy-Item lib\Ace\Ace-LICENSE.txt bin -Force
    Copy-Item lib\ExcelEditor\* bin\ExcelEditor -Force
    Copy-Item "$work\SimpleBrowser.exe" bin -Force
    Copy-Item "$work\SimpleBrowser.exe.config" bin -Force
    Copy-Item "$work\SimpleBrowserPDF.exe" bin -Force
    Copy-Item "$work\SimpleBrowserText.exe" bin -Force
    Copy-Item "$excel\ExcelEditor.exe" bin\ExcelEditor -Force
    Write-Host 'Build complete: bin\SimpleBrowser.exe' -ForegroundColor Green
}
finally {
    Pop-Location
}
