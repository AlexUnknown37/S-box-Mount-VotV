using System.Collections.Generic;

namespace Votv.Signals;

// Host -> client snapshots, serialized to JSON into [Sync] strings. DeskState changes every tick;
// DeskLists only when SignalReceiver.ListsVersion does. Properties (not fields) so System.Text.Json sees them.

public sealed class DeskState
{
	/// <summary>Breakers: computers/processing, download, coordinates/radar, playback, lights.</summary>
	public bool[] Power { get; set; }
	public float PowerRate { get; set; }
	public string Time { get; set; }
	public int Day { get; set; }
	public int Credits { get; set; }

	/// <summary>Sky map units (11840 x 5920): x0,y0,x1,y1,x2,y2.</summary>
	public float[] Vertices { get; set; }
	/// <summary>Triangle incircle x, y, radius (radius 0 = invalid triangle).</summary>
	public float[] Center { get; set; }
	/// <summary>Sky returns as x, y, radius triplets.</summary>
	public float[] Returns { get; set; }
	public bool[] ReturnWinding { get; set; }
	public float[] ReturnLife { get; set; }
	public float Ping { get; set; }
	public float PingTotal { get; set; }
	public string PingStatus { get; set; }
	public bool Locked { get; set; }
	/// <summary>The polarity direction matches the locked carrier (else the polarity filter passes nothing, unless module 4).</summary>
	public bool DirectionOk { get; set; }

	public string Signal { get; set; }
	public int SignalQuality { get; set; }
	public int SignalFreq { get; set; }
	public float DownloadRate { get; set; }
	public float DownloadSize { get; set; }
	public float Downloaded { get; set; }
	public float Detector { get; set; }
	public float Frequency { get; set; }
	public float Polarity { get; set; }
	public int Direction { get; set; }
	public float FMatch { get; set; }
	public float PMatch { get; set; }
	/// <summary>Soft dial readings (0–1) that rise as the filter nears the carrier, like VotV's frequency/polarity dials.</summary>
	public float FHint { get; set; }
	public float PHint { get; set; }
	public bool Slewing { get; set; }
	public bool CanSave { get; set; }
	public float Azimuth { get; set; }
	public float Elevation { get; set; }

	public string Processor { get; set; }
	public int ProcLevel { get; set; }
	public float ProcSize { get; set; }
	public float ProcessRate { get; set; }
	public bool Processing { get; set; }
	public float ProcProgress { get; set; }
	public int TargetLevel { get; set; }
	public int LevelCap { get; set; }

	public int Selected { get; set; }
	public string Playing { get; set; }
	public string PlayingStation { get; set; }

	public bool DroneOpen { get; set; }
	public bool LeaveAfter { get; set; }
	public float Delivery { get; set; }
	public string DroneMessage { get; set; }

	public float[] DishCalibration { get; set; }
	public bool[] DishMoving { get; set; }
	public float[] DishLevels { get; set; }

	public string Target { get; set; }
	/// <summary>Compass/radar target in Unreal metres (X north, Y east), or null.</summary>
	public float[] TargetPosition { get; set; }
	/// <summary>Radar groups visible: cams, orgs, bcns, macs.</summary>
	public bool[] Filters { get; set; }
	public List<Contact> Contacts { get; set; } = new();
	/// <summary>Radar origin (the radar console) in Unreal metres.</summary>
	public float[] RadarOrigin { get; set; }
	/// <summary>Radar range in metres at 1x zoom: 750, +50% per installed radar module (22–26).</summary>
	public float RadarRange { get; set; } = 750;
	/// <summary>ui_radar view offset in screen px (±250) and render scale (lerp(zoomMin, 3, alpha)).</summary>
	public float RadarPanX { get; set; }
	public float RadarPanY { get; set; }
	public float RadarZoom { get; set; } = 1;
	/// <summary>Radar alarm triggered by module 23 on new contacts until silenced by the physical lever.</summary>
	public bool RadarAlarm { get; set; }
	/// <summary>Radar sweep period in seconds: lerp(5, 2, (upg_radar_speed/16)²).</summary>
	public float RadarSweepSeconds { get; set; } = 5;
	public int RadarHistLevel { get; set; }
	public int RadarClearSerial { get; set; }
	/// <summary>BREAKER.EXE remote toggle countdowns active (per breaker 0..4).</summary>
	public bool[] PendingBreakers { get; set; }

	/// <summary>ui_coordinates selected: 0–2 a vertex, 3 the view ("explore mode").</summary>
	public int CoordTarget { get; set; }
	/// <summary>viewCoordinate in sky units (x, y); dishes aim here.</summary>
	public float[] View { get; set; }
	public float CoordCooldown { get; set; }
	public float CoordMaxCooldown { get; set; }
	/// <summary>Ping stage 1 outer, 2 inner, 3 ping (0 idle).</summary>
	public int PingStage { get; set; }
	/// <summary>Quick scan targets as x, y, remaining lifetime fraction at time of scan.</summary>
	public float[] QuickArrows { get; set; }
	public float QuickSeconds { get; set; }
	/// <summary>The coordinates log, oldest first.</summary>
	public string[] CoordLog { get; set; }

	/// <summary>Filter sweep speeds (frequency ±1000, polarity ±360 per second) and whether each sweep runs.</summary>
	public float FSpeed { get; set; }
	public float PSpeed { get; set; }
	public bool FSweep { get; set; }
	public bool PSweep { get; set; }

	/// <summary>cr1, cr2, cr3, radio: -1 offline, else live fuses.</summary>
	public int[] TowerHealth { get; set; }
	/// <summary>Fuse slots (0 empty, 1 live, 2 broken): cr1–cr3 eight each, then the radio tower's six.</summary>
	public int[] TowerFuses { get; set; }
	/// <summary>A transformer is down: every breaker is off and the panel ignores the levers until it is restarted.</summary>
	public bool BreakersLocked { get; set; }

	public int UnreadMail { get; set; }
	public bool TaskActive { get; set; }
	public int[] TaskSigRequired { get; set; }
	public int[] TaskSigCompleted { get; set; }
	/// <summary>Satellites of today's task not delivered yet (tech names).</summary>
	public string[] TaskDishes { get; set; }
}

public sealed class Contact
{
	/// <summary>"orgs" (players), "macs" (vehicles), "cams", "bcns", "npcs" (tagged votv-npc).</summary>
	public string Kind { get; set; }
	public string Name { get; set; }
	/// <summary>Unreal metres (X north, Y east).</summary>
	public float X { get; set; }
	public float Y { get; set; }
}

public sealed class DeskLists
{
	public string[] DishNames { get; set; }
	/// <summary>Unreal metres, x/y pairs by dish index.</summary>
	public float[] DishPositions { get; set; }
	public List<RecordRow> Archive { get; set; } = new();
	public List<RecordRow> Database { get; set; } = new();
	public List<UpgradeRow> Upgrades { get; set; } = new();
	public List<EmailRow> Emails { get; set; } = new();
}

public sealed class RecordRow
{
	public string Name { get; set; }
	public int Level { get; set; }
	public int Value { get; set; }
	public int Quality { get; set; }
	public int Frequency { get; set; }
	public float Size { get; set; }
	/// <summary>Fraction downloaded before saving (1 = complete).</summary>
	public float Integrity { get; set; } = 1;
	public float Azimuth { get; set; }
	public float Elevation { get; set; }
}

public sealed class UpgradeRow
{
	public string Id { get; set; }
	public string Name { get; set; }
	public string Description { get; set; }
	public int Level { get; set; }
	public int Max { get; set; }
	/// <summary>Price of the next level, -1 when maxed.</summary>
	public int Cost { get; set; }
}

public sealed class EmailRow
{
	public string From { get; set; }
	public string Subject { get; set; }
	public string Body { get; set; }
	public string Time { get; set; }
	/// <summary>enum_emailChars friendly name (same as From).</summary>
	public string Sender { get; set; }
	public int Day { get; set; }
	public int Hour { get; set; }
	public int Minute { get; set; }
	/// <summary>Unread (struct_email.new).</summary>
	public bool New { get; set; }
	/// <summary>txt_emailtime: "HH:MM D:Z".</summary>
	public string Stamp { get; set; }
}
