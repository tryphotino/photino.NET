# Changelog

## 4.1.0

- Windows now reuses callbacks for cross-thread `Invoke` calls to limit native memory growth in long-running applications that send frequent web messages (tryphotino/photino.Native#171).
