using AISV.Core.Diagnostics;
using StardewModdingAPI;

namespace AISV.Game;

/// <summary>把 SMAPI 的 Monitor 包成 Core 的日志接口。加锁串行化多线程写日志，防止并发触发 SMAPI BufferedFileStreamStrategy.WriteSpan 异常。</summary>
public sealed class SmapiLog : ILog
{
	private readonly IMonitor _monitor;
	private readonly object _gate = new();

	public SmapiLog(IMonitor monitor)
	{
		_monitor = monitor;
	}

	public void Trace(string message) => LogLocked(message, LogLevel.Trace);

	public void Debug(string message) => LogLocked(message, LogLevel.Debug);

	public void Info(string message) => LogLocked(message, LogLevel.Info);

	public void Warn(string message) => LogLocked(message, LogLevel.Warn);

	public void Error(string message) => LogLocked(message, LogLevel.Error);

	private void LogLocked(string message, LogLevel level)
	{
		lock (_gate)
		{
			_monitor.Log(message, level);
		}
	}
}
