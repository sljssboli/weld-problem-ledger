# 测试报告（当前版本）

- **项目**：焊装现场问题台账系统
- **当前版本**：`v2.0.6`
- **最近一次验证**：2026-12-26 11:56（DESKTOP-VVN3IM4 · Microsoft Windows NT 10.0.19045.0 · `powershell -ExecutionPolicy Bypass -File scripts\release.ps1 -VerifyOnly`）
- **历史版本归档**：[docs/test-reports/](test-reports/)（按版本存为 `vX.Y.Z.md`，发版时自动归档上一版）

> 本文件由 `scripts/release.ps1` 在验证/发版时自动重写，只保留「当前版本 + 最近一次命令输出摘要」，用例数取自实际命令输出；请勿手工追加历史记录。历史版本文档（含 §14.2 验收用例对照、已知限制）见 [docs/test-reports/](test-reports/)。

## 最近一次命令输出摘要

| 步骤 | 命令 | 结果 |
|---|---|---|
| Web 构建 | `npm run build（tsc -b && vite build）` | 通过：built in 4.29s；JS 1,404.99 kB / gzip 399.65 kB；CSS 15.11 kB / gzip 3.84 kB |
| 服务端单元测试 | `dotnet test tests\ProblemLedger.Server.Tests` | 通过：**133 通过 / 0 失败 / 0 跳过**（总计 133） |
| 手机端静态检查 | `flutter analyze` | 通过：No issues found! (ran in 2.8s) |
| 手机端单元测试 | `flutter test` | 通过：**7 通过 / 0 失败** |

**汇总**：4/4 项通过

### 原始输出摘录

```text
✓ 41 modules transformed.
../server/wwwroot/index.html                     0.43 kB │ gzip:   0.31 kB
../server/wwwroot/assets/index-C7ax0_l0.css     15.11 kB │ gzip:   3.84 kB
../server/wwwroot/assets/index-xwTbpCSe.js   1,404.99 kB │ gzip: 399.65 kB
✓ built in 4.29s
已通过! - 失败:     0，通过:   133，已跳过:     0，总计:   133，持续时间: 4 s - ProblemLedger.Server.Tests.dll (net10.0)
No issues found! (ran in 2.8s)
00:01 +7: All tests passed!
```
