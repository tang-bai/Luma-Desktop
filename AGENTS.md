# Luma Desktop 开发约定

所有本地调试、Bug 修复后的构建和回归验证统一使用以下目录中的程序及配套文件。

~~~text
F:\DeepSeekHarness项目\Yamby\src\bin\Debug\net10.0-windows
~~~

在项目根目录运行以下命令，避免 SDK 自动追加 win-x64 子目录。

~~~powershell
.\.tools\dotnet.exe build .\src\Luma.csproj -c Debug -p:AppendRuntimeIdentifierToOutputPath=false
~~~

构建成功后，只启动上述目录直属的 Luma.exe，并向用户提供这个固定路径。若文件被占用，先解决占用再原地重建。不要改用子目录、临时目录、Release 或 dist 中的副本。正式发布打包按 README.md 的发布流程执行。
