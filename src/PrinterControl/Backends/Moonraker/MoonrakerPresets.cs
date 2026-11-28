using System.Text.Json;
using PrinterControl.Core;

namespace PrinterControl.Backends.Moonraker;

// Klipper has no temperature presets; Mainsail and Fluidd keep their own in Moonraker's database:
// Mainsail under "mainsail" "presets.presets.<id>", Fluidd under "fluidd" "uiSettings.dashboard.tempPresets".
internal static class MoonrakerPresets
{
	public static async Task<IReadOnlyList<TemperatureProfile>> ReadAsync(MoonrakerRpc rpc, CancellationToken cancellationToken)
	{
		var mainsail = await ReadItemAsync(rpc, "mainsail", "presets", cancellationToken);
		var fluidd = await ReadItemAsync(rpc, "fluidd", "uiSettings", cancellationToken);
		return Parse(mainsail, fluidd);
	}

	internal static IReadOnlyList<TemperatureProfile> Parse(JsonElement? mainsail, JsonElement? fluidd)
	{
		var presets = new List<JsonElement>();
		if (mainsail?.Obj("presets") is { } byId)
		{
			presets.AddRange(byId.EnumerateObject()
				.Select(p => p.Value)
				.OrderBy(p => p.Str("name"), StringComparer.OrdinalIgnoreCase));
		}

		if (fluidd?.Obj("dashboard")?.Arr("tempPresets") is { } list)
		{
			presets.AddRange(list.EnumerateArray());
		}

		var profiles = new List<TemperatureProfile>();
		foreach (var preset in presets)
		{
			if (preset.Str("name")?.Trim() is not { Length: > 0 } name
				|| profiles.Any(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))
				|| ToProfile(name, preset.Obj("values")) is not { } profile)
			{
				continue;
			}

			profiles.Add(profile);
		}

		return profiles;
	}

	private static TemperatureProfile? ToProfile(string name, JsonElement? values)
	{
		double? extruder = null, bed = null, chamber = null;
		foreach (var entry in values?.EnumerateObject() ?? default)
		{
			// Mainsail marks a heater the preset sets with "bool", Fluidd with "active"; Fluidd also writes -1 for unset.
			var target = entry.Value;
			if ((target.Bool("bool") ?? target.Bool("active")) != true
				|| target.Str("type") is { } type && type != "heater"
				|| target.Num("value") is not (>= 0 and var value))
			{
				continue;
			}

			switch (entry.Name)
			{
				case "extruder":
					extruder = value;
					break;
				case "heater_bed":
					bed = value;
					break;
				case "heater_generic chamber" or "chamber":
					chamber = value;
					break;
			}
		}

		return extruder is null && bed is null && chamber is null ? null : new TemperatureProfile(name, extruder, bed, chamber);
	}

	private static async Task<JsonElement?> ReadItemAsync(MoonrakerRpc rpc, string space, string key, CancellationToken cancellationToken)
	{
		try
		{
			var item = await rpc.CallAsync("server.database.get_item", new { @namespace = space, key }, cancellationToken);
			return item.Obj("value");
		}
		catch (PrinterException)
		{
			return null;
		}
	}
}
