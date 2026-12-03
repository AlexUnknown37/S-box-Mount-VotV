// The loaded world as this peer sees it; duo.sh diffs the host's and the client's answers.
var scene = Game.ActiveScene;
await Task.Delay(1500, cancellationToken);
string At(Vector3 p) => $"{MathF.Round(p.x / 4) * 4},{MathF.Round(p.y / 4) * 4},{MathF.Round(p.z / 4) * 4}";
var atv = scene.GetAllComponents<Votv.VotvAtv>().First();
var light = scene.GetAllComponents<Votv.VotvLightSwitch>().First();
var persisted = scene.GetAllObjects(true).Where(o => o.Name == "Duo persisted prop").Select(o => At(o.WorldPosition)).ToArray();
var clock = scene.GetAllComponents<Votv.VotvDayNight>().First();
var soda = scene.GetAllComponents<Votv.VotvPropMeta>().First(p => p.PropId == "sn_soda_0" && p.GameObject.Network.Active && !p.GameObject.Tags.Has("votv-placement"));
var mapProps = scene.GetAllObjects(false).Where(g => g.Tags.Has("votv-placement") && g.Network.OwnerTransfer == OwnerTransfer.Takeover && g.GetComponent<Rigidbody>(true) is not null && g.GetComponent<Votv.VotvPropMeta>(true) is { CanCollect: true }).OrderBy(g => g.Id).Take(2).ToArray();
return new { Atv = At(atv.WorldPosition), Fuel = MathF.Round(atv.Fuel), Battery = MathF.Round(atv.Battery), SwitchOn = light.On,
	Persisted = persisted, MovedMapProp = At(mapProps[0].WorldPosition), Soda = At(soda.WorldPosition), PostSaveProps = scene.GetAllObjects(true).Count(o => o.Name == "Duo post-save prop"), Day = clock.DayNumber };
