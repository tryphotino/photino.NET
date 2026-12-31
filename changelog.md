# Changelog

## 4.1.0

- Call `SetSingleInstanceMode(true)` before `WaitForClose()` to skip duplicate launches. Supply a message to show a native warning, or an `instanceId` to distinguish apps or documents. Multi-instance launches remain enabled by default (tryphotino/photino.Native#111).
