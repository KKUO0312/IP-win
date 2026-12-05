$csc = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$ref = 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319'

& $csc /nologo /target:winexe /optimize+ `
  /win32icon:"$PSScriptRoot\app.ico" `
  /out:"$PSScriptRoot\ConnectivityWidget.exe" `
  /r:"$ref\WPF\PresentationCore.dll" `
  /r:"$ref\WPF\PresentationFramework.dll" `
  /r:"$ref\WPF\WindowsBase.dll" `
  /r:"$ref\System.Xaml.dll" `
  /r:"$ref\System.Net.Http.dll" `
  /r:"$ref\System.Windows.Forms.dll" `
  /r:"$ref\System.Drawing.dll" `
  /r:"$ref\System.Web.Extensions.dll" `
  "$PSScriptRoot\Program.cs"

if ($LASTEXITCODE -eq 0) {
  Write-Host "Build succeeded: $PSScriptRoot\ConnectivityWidget.exe"
} else {
  exit $LASTEXITCODE
}
