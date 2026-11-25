<!--
 * FilePath    : pbi-utils\src\PbiUtils.Infrastructure\SampleData\README.md
 * Author      : jiaopengzi
 * Blog        : https://jiaopengzi.com
 * Copyright   : Copyright (c) 2026 by jiaopengzi, All Rights Reserved.
 * Description : 示例资源来源, 完整清单与目录事务边界.
-->

# 示例资源

pbi-utils 在最初迁入的示例基础上持续开发，当前示例数据、PBIP 模板及生成行为均以本仓库的资源和代码为准。上游项目仅作历史存档参考。[原始来源及迁入时的提交](https://github.com/jiaopengzi/Power-BI-custom-sample-data/tree/197aaf4b6c3fac28990814851640c21796d49263)

[资源清单](manifest.json) 的 `files` 记录本项目当前 55 个资源文件的相对路径、字节数和 SHA-256，其中 5 个为地理和姓名数据，50 个为 PBIP 语义模型和报表文件。`upstream` 和 `commit` 记录最初迁入时的来源。

当前模板包含 `Measure`、`Calendar`、`Hour24`、`MQHY`、`RefreshTime` 等表，以及计算组 `Unit`。调整模型对象名称时，同步核对文件名、分区、关系、度量值、Q&A、报表视觉对象和模型关系视图中的引用。销售目标按门店编号关联门店、城市及省份维度，分区与语言元数据采用相同字段。

模板保留 `.platform` 与 `.pbi/editorSettings.json` 等必要隐藏资源。`cache.abf`、`localSettings.json`、`.mimosa` 不在清单, 也被资源声明明确排除。JSON 和来源模板不添加源文件注释, 避免破坏格式。测试对照当前清单与实际程序集资源验证每个文件的哈希、大小和必要隐藏条目。

全量生成将 `Path` 参数指向输出目录中的 `data`，并按请求的起止年份设置 `PbiUtilsCalendar` 调用。配套日期表包含农历字段，支持 2000 至 2099 年。增量仅扩张日期范围。修改前核验表和函数绑定，修改后同步日期选项、调用指纹和表归属。增量不读取或迁移旧表名/缺自动编号的事实 CSV, 旧输出目录不自动升级, 请使用新目录全量生成; 不补回用户已删除的模板或目标 CSV。示例生成器接受 `zh-cn` 和 `en-us` 两种 `locale`，两者使用相同的中文 CSV 字段和数据生成规则。路径中的 `#` 在 M 字符串中转义为 `#(#)`, 使目录名得到正确的字面值。

固定产物为 `data` 内 11 张 BOM UTF-8 CSV 和 `pbip` 内完整模板。全量覆盖同名资源, 保留两个子目录中不属于固定产物的额外文件; 清空删除 11 张固定 CSV 和**整个 `pbip` 目录**, 因而宿主确认必须明确包括用户放入其中的额外文件。`data` 额外条目及输出根内其他文件保留。只有 PBIP、部分 CSV 或损坏 CSV 也能选中并经明确覆盖后修复; 统计读取严格报损坏, 增量仍要求四张基础表。

两个产物子树先在同盘随机隔离目录生成, 完成模板、统计和内容基线复核后发布。准备失败或取消清理隔离目录; 发布开始后排空不可取消, 两目录移动失败按反向顺序恢复。文件占用或权限错误触发回滚且原有产物全部恢复时，共享回执记录确定失败 `SAMPLE_PUBLISH_ROLLED_BACK`，释放占用或修正权限后可重新操作。目标及其祖先、产物子树拒绝重解析节点; 发布复核基线变化时保留外部内容。该流程不是跨进程、断电或崩溃后的持久多目录事务。若自动恢复也失败, 保留隔离现场并返回 `SAMPLE_RECOVERY_REQUIRED`; 发布成功后的隔离清理失败写安全业务日志, 不改写已提交成功事实。
