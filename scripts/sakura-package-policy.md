# Pane Sakura 安装包检查

在写入发布文件前和解压后，按 UTF-8、Latin-1 和 UTF-16LE 扫描载荷及安装程序。任何命中都要通过来源和内容复核。

```forbidden
[a-z]:[\\/]+Users[\\/]+[^\\/\r\n\x00]+[\\/]+(?:\.ssh|\.codex|\.aws|AppData|Documents|Desktop|Downloads|source|projects)[\\/]+
(?<PaneExample>-----BEGIN (?:RSA |EC |OPENSSH |ENCRYPTED )?PRIVATE KEY-----(?:\x00|[A-Za-z0-9+/=\r\n]{1,4096}-----END (?:RSA |EC |OPENSSH |ENCRYPTED )?PRIVATE KEY-----)?)
(?:github_pat_|gh[pousr]_)[a-zA-Z0-9_]{25,}
(?<PaneExample>(?:sk-proj-|sk-ant-api\d+-)[a-zA-Z0-9_-]{24,})
[\\/]PaneTools[\\/]Text-\d{6}[\\/]
[\\/]Pane-Sakura-Test[\\/]data[\\/]
[\\/]layout-backups[\\/]\d{8}-\d{6}-
```

`PaneExample` 只接受主程序内六种逐字节复核的已知示例。它们来自上游 3213e5c 的 `ClipboardSample.cs`、`SecretVaultSample.cs`、`SettingsView.Agent.cs` 和运行时的空字符结尾 PEM 标记。扫描器逐一比较完整命中的 SHA-256，仍会继续扫描同一文件中的其他内容。新增或修改示例须人工复核。
