
YunoPDF 1.0.3 -- 源码包
===========================

这是 YunoPDF 的完整源码，随 GitHub Release 发布。

构建
----
  dotnet build src\YunoPDF\YunoPDF.csproj -c Release
  dotnet run   --project src\YunoPDF\YunoPDF.csproj

打包成单文件 exe：
  powershell -ExecutionPolicy Bypass -File tools\build-dist.ps1

测试
----
  dotnet run --project tools\SmokeTest\SmokeTest.csproj     # 核心逻辑 12 项
  dotnet run --project tools\ClickTest\ClickTest.csproj     # 指针交互 33 项

许可
----
  应用代码 MIT，见 LICENSE。
  第三方组件（Avalonia / SkiaSharp / PDFium / CommunityToolkit.Mvvm 等）许可见
  THIRD-PARTY-NOTICES.txt。分发二进制时须一并提供这两个文件。

  注意：本包不含 NuGet 包缓存，需要能访问 nuget.org。