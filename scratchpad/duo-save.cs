var spawn = typeof(Votv.VotvPlayerSystem).Assembly.GetType("Votv.VotvInventory").GetMethod("Spawn");
GameObject Spawn(Votv.VotvItem item, Vector3 position) =>
	(GameObject)spawn.Invoke(null, new object[]{item,position,Rotation.Identity,Vector3.Zero,Guid.Empty,null});
var scene=Game.ActiveScene;
var save=typeof(Votv.VotvPlayerSystem).Assembly.GetType("Votv.VotvSave");
const string slot="votv_save_slot0.json";
var original=FileSystem.Data.FileExists(slot) ? FileSystem.Data.ReadAllText(slot) : null;
var atv=scene.GetAllComponents<Votv.VotvAtv>().First();
var light=scene.GetAllComponents<Votv.VotvLightSwitch>().First();
var mapProps = scene.GetAllObjects(false).Where(g => g.Tags.Has("votv-placement") && g.Network.OwnerTransfer == OwnerTransfer.Takeover && g.GetComponent<Rigidbody>(true) is not null && g.GetComponent<Votv.VotvPropMeta>(true) is { CanCollect: true }).OrderBy(g => g.Id).Take(2).ToArray();
var placed=mapProps[0];
// The client moved this one last, so it simulates it: take it back or the host's changes below never apply.
placed.Network.TakeOwnership();
await Task.Delay(400,cancellationToken);
if (placed.IsProxy) throw new Exception("Host could not take the map prop back from the client");
var placedBody=placed.GetComponent<Rigidbody>();
var soda=scene.GetAllComponents<Votv.VotvPropMeta>().First(p=>p.PropId=="sn_soda_0" && p.GameObject.Network.Active && !p.GameObject.Tags.Has("votv-placement")).GameObject;
if (!soda.IsProxy) throw new Exception("The soda should still be the client's to simulate");
placedBody.MotionEnabled=false;
placed.WorldPosition+=Vector3.Up*22;
var placedAt=placed.WorldPosition;
var spawnAt=placedAt+Vector3.Up*38;
var spawned=Spawn(new Votv.VotvItem{ DisplayName="Duo persisted prop" }, spawnAt);
spawnAt=spawned.WorldPosition;
var atvAt=atv.WorldPosition+Vector3.Up*4;
atv.WorldPosition=atvAt;
atv.Fuel=46;
atv.Battery=53;
light.On=false;
var args=new object[]{scene,null};
void Run(string method)
{
	if (!(bool)save.GetMethod(method).Invoke(null,args)) throw new Exception((string)args[1]);
}
try
{
	Run("Save");
	var json=FileSystem.Data.ReadAllText(slot);
	using var doc=System.Text.Json.JsonDocument.Parse(json);
	var root=doc.RootElement;
	var players=root.GetProperty("Players");
	var remote=Connection.All.First(c=>!c.IsHost).SteamId.ToString();
	var peer=players.GetProperty(remote);
	if (root.GetProperty("Version").GetInt32()!=3 || peer.GetProperty("Health").GetSingle()!=73 ||
		!peer.GetProperty("Hotbar").GetRawText().Contains("Duo remote target")) throw new Exception("Remote player was missing from v3 save");
	placed.WorldPosition+=Vector3.Up*200;
	spawned.Destroy();
	var extra=Spawn(new Votv.VotvItem{DisplayName="Duo post-save prop"},placedAt);
	atv.WorldPosition+=Vector3.Up*100;
	atv.Fuel=9;
	atv.Battery=11;
	light.On=true;
	// duo-wreck.cs on the client sees the fuel drop and carries its soda off; Load must take it back and return it.
	var sodaAt=soda.WorldPosition;
	for (var i=0; i<160 && soda.WorldPosition.Distance(sodaAt)<50; i++) await Task.Delay(250,cancellationToken);
	if (soda.WorldPosition.Distance(sodaAt)<50 || !soda.IsProxy) throw new Exception($"The client never carried its soda off (moved {soda.WorldPosition.Distance(sodaAt):0}, proxy {soda.IsProxy})");
	if (placed.WorldPosition.Distance(placedAt)<150) throw new Exception("The host's own displacement of the map prop did not apply");
	Run("Load");
	if (soda.WorldPosition.Distance(sodaAt)>2 || soda.IsProxy) throw new Exception($"Load did not take the client-owned soda back: {soda.WorldPosition} expected {sodaAt}, proxy {soda.IsProxy}");
	var restored=scene.GetAllObjects(true).SingleOrDefault(o=>o.Name=="Duo persisted prop");
	if (restored==null || restored.WorldPosition.Distance(spawnAt)>1 || extra.Active || placed.WorldPosition.Distance(placedAt)>1 ||
		atv.WorldPosition.Distance(atvAt)>1 || atv.Fuel!=46 || atv.Battery!=53 || light.On)
		throw new Exception($"World restore failed: spawned={restored?.WorldPosition} expected={spawnAt}; extra={extra.IsValid()}; placed={placed.WorldPosition}/{placedAt}; ATV={atv.WorldPosition}/{atvAt},{atv.Fuel},{atv.Battery}; light={light.On}");

	await Task.Delay(300,cancellationToken);
	if (extra.IsValid()) throw new Exception("Post-save prop was still present after the engine's destroy pass.");
	foreach (var version in new[] {1,2})
	{
		var legacy=version==1 ? "{\"Version\":1,\"Day\":3,\"CarriedTokens\":[\"mre\"]}" :
			"{\"Version\":2,\"Day\":4,\"Hotbar\":[{\"Item\":{\"DisplayName\":\"legacy mre\",\"PropId\":\"mre\"}}]}";
		FileSystem.Data.WriteAllText(slot,legacy);
		Run("Load");
		var clock=Votv.VotvDayNight.Find(scene);
		if (clock.DayNumber!=version+2) throw new Exception($"Version {version} did not load");
	}
	FileSystem.Data.WriteAllText(slot,json);
	Run("Load");
	return new { Version=3, LegacyVersions=new[]{1,2}, SavedPeers=players.EnumerateObject().Count(), PlacedProp=placed.WorldPosition, SpawnedProp=restored.WorldPosition, Atv=atv.WorldPosition, atv.Fuel, atv.Battery, SwitchOn=light.On, ClientOwnedSodaRestored=soda.WorldPosition };
}
finally
{
	if (original==null) FileSystem.Data.DeleteFile(slot);
	else FileSystem.Data.WriteAllText(slot,original);
}
