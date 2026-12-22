# 贡献指南

## 签署方式（DCO）

本项目采用 DCO（开发者原创声明），不需要额外的 CLA 协议。

每次提交前，在提交信息末尾加一行：

```
Signed-off-by: 你的姓名 <你的邮箱>
```

```bash
git commit -s -m "feat(core): 增加温湿度传感器设备类型"
```

`-s` 会自动加上这一行。没有这一行的提交无法被合入。

## 从哪里下手

按难度从低到高：

| 任务 | 需要掌握 | 说明 |
| --- | --- | --- |
| 修文档、改错字 | 无 | `docs/` 与 `README.md` |
| 写示例客户端 | 目标语言基础 | `samples/` 下加一个「学生怎么连」的示例 |
| 加一个新设备类型 | C# 基础 | 实现 `IComponent` + 写点位与寄存器绑定，**不需要动内核** |
| 加一个新场景模板 | JSON | 写一份场景定义，导入平台即可运行 |
| 加协议支持 | C# + 协议知识 | 实现 `IProtocolAdapter`，加互操作测试 |
| 改仿真内核 | C# + 数值 | **慎重**：改动前先在 Issue 里说明动机与影响面 |

设计意图：新设备类型是**加法**而不是**改法**。这是为了让不熟悉内核的贡献者也能参与，同时让单人维护者扛得住。

## 开发约定

- 代码风格跟随 `.editorconfig`，提交前跑一次 `dotnet build` 与 `dotnet test`
- 提交信息用中文或英文都可以，格式建议 `type(scope): 摘要`，type 取 `feat` / `fix` / `docs` / `test` / `chore` / `refactor`
- 新增依赖必须同步登记到 `Directory.Packages.props`，并在 PR 里说明许可证
- 涉及仿真内核（`SimYard.Core`）的改动需要至少一个单元测试，且必须保持确定性：相同初始条件下推进相同步数，结果逐位一致
- 涉及协议的实现改动，必须补互操作测试（真实的第三方客户端），不能只靠自测

## 发布流程

版本号遵循语义化版本：预发布用 `0.1.0-rc.1` 这类形式，正式版用 `0.1.0`。每次发布按下面步骤走，缺一步都不算发布完成。

1. **改版本号**（只改这几处，且必须一致）：
   - `Directory.Build.props` 的 `<Version>`；
   - `web/package.json` 的 `version`（可选，但保持一致便于追溯）；
   - `CHANGELOG.md`：把「未发布」下的条目移到新版本标题 `## [x.y.z] - YYYY-MM-DD`，并补上对比链接。
2. **本地验证**：`dotnet build SimYard.slnx -c Release`、`dotnet test SimYard.slnx -c Release --no-build`、`(cd web && npm ci && npm run build)` 全部通过。
3. **提交并推送 `main`**：一次提交（`chore(release): vx.y.z`），同时推到两个远程仓库：

   ```bash
   git push github main
   git push origin main
   ```

   `github` 指 `git@github.com:myhfw003/simulation-equipment-platform.git`；`origin` 指 `git@gitee.com:myhfw003/simulation-equipment-platform.git`。两站必须保持同一个 `main`。
4. **打标签并推送**：

   ```bash
   git tag -a vx.y.z -m "vx.y.z：<一句话说明>"
   git push github vx.y.z
   git push origin vx.y.z
   ```

5. **由标签触发的流水线**（`.github/workflows/release.yml`）会校验标签与 `Directory.Build.props`、`CHANGELOG.md` 一致，重跑测试与前端构建，再构建 `linux/amd64` 与 `linux/arm64` 镜像并推送 `ghcr.io/myhfw003/simyard:x.y.z` 与 `:latest`。到 GitHub Actions 页面确认 `release` 流水线全绿。
6. **两站各建一份 Release**：
   - GitHub：用 `gh release create vx.y.z --prerelease（预发布时） --title "vx.y.z" --notes-file <本版本条目>`，或网页操作；
   - Gitee：用 `gitee release create myhfw003/simulation-equipment-platform vx.y.z --name "vx.y.z" --notes "…"`（预发布加 `--prerelease`），入口也可在网页「发行版」。
   - 两处说明直接用 `CHANGELOG.md` 里本版本的条目，并写明镜像地址与部署说明链接（`docs/18-部署说明.md`）。
7. **部署侧换版本**：在 `deploy/.env` 把 `SIMYARD_IMAGE_TAG` 改成新版本号，然后 `docker compose pull && docker compose up -d`（自建镜像则 `up -d --build`）。

回滚：把 `SIMYARD_IMAGE_TAG` 改回上一版本并 `docker compose up -d`；数据库迁移只向前，若新版本已迁移过库，先用升级前的备份恢复（见 `docs/16-备份与恢复.md`）。

## 认领工作

Issue 里会用 `good first issue` 与 `help wanted` 标签标记适合新贡献者的任务。认领前先留言，避免重复劳动。

## 提问

技术问题优先开 Issue；实现方案不确定的，先开 Issue 讨论再动手，可以少走很多弯路。
