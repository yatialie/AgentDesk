# 第三方组件

AgentDesk 的 MIT 许可证适用于项目自有内容。以下组件及其传递依赖沿用各自的许可和署名。

| 组件 | 许可证、署名与源码 |
| --- | --- |
| Node.js 26.13.1 | `third-party/node/LICENSE` 随源码提交，发行包中位于 `runtime/LICENSE`。[该版本源码和构建产物](https://nodejs.org/dist/v26.13.1/) |
| .NET 8 与 WPF | 发行包附带 .NET 许可和第三方声明。[.NET 桌面运行时](https://github.com/dotnet/runtime) · [WPF 源码](https://github.com/dotnet/wpf) |
| Microsoft WebView2 SDK 1.0.4370.26 | 发行包中 `licenses/WebView2-LICENSE.txt` 和 `licenses/WebView2-NOTICE.txt`。[NuGet 软件包](https://www.nuget.org/packages/Microsoft.Web.WebView2/1.0.4370.26) |
| AvalonEdit 6.3.1.120 | MIT。源码仓库中为 `third-party/AvalonEdit-LICENSE.txt`，发行包中为 `licenses/AvalonEdit.txt`。[项目源码](https://github.com/icsharpcode/AvalonEdit) |
| Flyfish File Viewer 3.3.7 与前端依赖 | 查看器许可证和依赖声明位于发行包 `viewer/` 下，预置资源的声明位于 `viewer/file-viewer/` 下。[查看器源码](https://github.com/flyfish-dev/file-viewer) · [依赖锁定版本](viewer/package-lock.json) |
| occt-import-js 0.0.23 和 Open CASCADE | LGPL-2.1，Open CASCADE 附带其许可证例外条款。完整声明见 `viewer/OCCT-NOTICE.txt`。从对应源码构建后，可以替换 `viewer/node_modules/@file-viewer/geometry-engine/dist/vendor/occt.cjs` 并运行 `npm run build` 重新构建查看器。[occt-import-js 源码](https://github.com/kovacsv/occt-import-js/tree/c2148e54b456b571238d35cac037d304053d64b2) · [Open CASCADE 源码](https://github.com/Open-Cascade-SAS/OCCT/tree/d2abb6d844231cb8f29be6894440874a4700e4a5) |
