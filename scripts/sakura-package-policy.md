# Pane Sakura 安装包检查

在写入发布文件前和解压后，按 UTF-8、Latin-1 和 UTF-16LE 扫描载荷及安装程序。任何命中都要通过来源和内容复核。

```forbidden
[a-z]:[\\/]+Users[\\/]+[^\\/\r\n\x00]+[\\/]+(?:\.ssh|\.codex|\.aws|AppData|Documents|Desktop|Downloads|source|projects)[\\/]+
-----BEGIN (?:RSA |EC |OPENSSH |ENCRYPTED )?PRIVATE KEY-----
(?:github_pat_|gh[pousr]_)[a-zA-Z0-9_]{25,}
(?:sk-proj-|sk-ant-api\d+-)[a-zA-Z0-9_-]{24,}
[\\/]PaneTools[\\/]Text-\d{6}[\\/]
[\\/]Pane-Sakura-Test[\\/]data[\\/]
[\\/]layout-backups[\\/]\d{8}-\d{6}-
```
