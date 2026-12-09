using System;
using System.Collections.Generic;
using System.IO;
using AISV.Core.Config;
using Newtonsoft.Json.Linq;
using StardewModdingAPI;

namespace AISV.Integrations.Config;

/// <summary>
/// 写 config.json。写完后把旧文件里有、新文件里没有的未知键原样补回去，避免丢失其它配置字段。
/// </summary>
public static class ConfigWriter
{
	public static void Write(IModHelper helper, ModConfig config)
	{
		string path = Path.Combine(helper.DirectoryPath, "config.json");
		JObject? before = Read(path);
		helper.WriteConfig(config);
		if (before == null || Read(path) is not JObject after)
		{
			return;
		}
		bool added = false;
		foreach (KeyValuePair<string, JToken?> pair in before)
		{
			if (after.Property(pair.Key, StringComparison.OrdinalIgnoreCase) == null)
			{
				after[pair.Key] = pair.Value?.DeepClone();
				added = true;
			}
		}
		if (added)
		{
			try
			{
				File.WriteAllText(path, after.ToString());
			}
			catch (Exception)
			{
				// 补不回去也不影响这次的设置。
			}
		}
	}

	private static JObject? Read(string path)
	{
		try
		{
			return File.Exists(path) ? JObject.Parse(File.ReadAllText(path)) : null;
		}
		catch (Exception)
		{
			return null;
		}
	}
}
