# ArmorControl 发布约定

当前开发版本为 `0.1.4-dev`。下列 0.1.3 安装包保留了性能优化前的基线。

- 固定 Release 存放目录：`D:\KSP\KSP_Git\ArmorControl_Release`
- 当前导出版本：`0.1.3`（导出不代表已上传发布）
- 安装包：`ArmorControl-0.1.3.zip`
- 校验文件：`ArmorControl-0.1.3.zip.sha256`（SHA-256）
- 包内根目录为 `GameData/ArmorControl`，可解压合并到 KSP 安装目录。
- 仅发布运行时 DLL、网页（包含 Localization）、默认配置、中英 README 和 CHANGELOG。
- 不发布 Git 元数据、源码、审核/编译中间产物或个人 settings.cfg。
- 本地专用打包入口位于 KSP 根目录的 `BuildTools/ArmorControl.PackageRelease.ps1`。传给 `-Version` 的版本号应与待打包源码一致。
  脚本执行编译及离线回归验证；同名发布包已存在时拒绝覆盖。
