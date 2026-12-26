# 历史调研产物（original-dev，归档）

本目录保存项目最早期的需求调研脚本与导出文本，**全部是历史产物，不是构建输入、不属于任何构建/测试/发布流程，也不会被应用引用**。归档目的是保留设计来源与可追溯性，不保证可运行。

| 文件 | 历史用途 |
| --- | --- |
| `extract_media.py` | 从原始开发文档 `.docx` 解包 `word/media/*` 图片并导出 `word/document.xml`（输出到 `docx_media/`） |
| `inspect_xml.py` | 用 lxml 检查原始开发文档 `document.xml` 的 body 子元素结构（段落/表格顺序） |
| `list_zip.py` | 列出原始开发文档 `.docx` 的 zip 条目 |
| `read_doc.py` | 用 python-docx 打印原始开发文档的段落、样式与表格 |
| `doc_text.txt` | 从原始开发文档提取的纯文本（历史调研快照） |
| `xml_dump.txt` | 原始开发文档 `document.xml` 的一次格式/内容转储 |
| `xml_dump2.txt` | 同一文档的第二次转储，与 `xml_dump.txt` 内容基本重复（历史重复产物，保留未删） |

注意：

- 4 个 `.py` 脚本里**硬编码了作者本机的桌面路径**（`C:\Users\qmy\Desktop\...docx`），在其它机器/本仓库中不能直接运行；如确需复用，请自行改成参数或用环境变量指定文档路径。
- `xml_dump.txt` 与 `xml_dump2.txt` 是同一份原始文档的重复转储，仅保留作对照。
- 根目录的 `docx_media/`（若存在）是 `extract_media.py` 的输出目录（当前为空），同样不属于构建产物。
- 当前需求与实现以仓库根目录 `README.md`、`ARCHITECTURE.md` 与 `RELEASE_NOTES-*.md` 为准。
