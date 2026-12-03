var scene = Game.ActiveScene;
var clock = scene.GetAllComponents<Votv.VotvDayNight>().First();
var recv = scene.GetAllComponents<Votv.VotvReceiver>().First();
var desk = recv.GetType().GetProperty("Desk", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(recv);
var vend = scene.GetAllComponents<Votv.VotvVending>().First(x => x.Kind == "soda");
var terminal = scene.GetAllComponents<Votv.VotvComputer>().First(c => c.Station == "Terminal" && c.Title.Contains("ROOT"));
var atv = scene.GetAllComponents<Votv.VotvAtv>().First();
var mapProps = scene.GetAllObjects(false).Where(g => g.Tags.Has("votv-placement") && g.Network.OwnerTransfer == OwnerTransfer.Takeover && g.GetComponent<Rigidbody>(true) is not null && g.GetComponent<Votv.VotvPropMeta>(true) is { CanCollect: true }).OrderBy(g => g.Id).Take(2).ToArray();
string At(Vector3 p) => $"{MathF.Round(p.x / 4) * 4},{MathF.Round(p.y / 4) * 4},{MathF.Round(p.z / 4) * 4}";
return new { Clock = clock.Tracker, sync = scene.GetAllComponents<Votv.VotvWorldSync>().Count(), Points = desk.GetType().GetProperty("Credits").GetValue(desk),
	Vend = vend.GameObject.Id, Terminal = terminal.GameObject.Id, ReadoutLength = terminal.Readout?.Length,
	Soda = scene.GetAllComponents<Votv.VotvPropMeta>().Where(p => p.PropId == "sn_soda_0" && p.GameObject.Network.Active && !p.GameObject.Tags.Has("votv-placement")).Select(p => new { p.GameObject.Id, At = $"{MathF.Round(p.WorldPosition.x / 4) * 4},{MathF.Round(p.WorldPosition.y / 4) * 4},{MathF.Round(p.WorldPosition.z / 4) * 4}" }).ToArray(),
	MapProp = new { mapProps[0].Id, mapProps[0].Name, At = At(mapProps[0].WorldPosition) },
	Atv = atv.GameObject.Id, Fuel = MathF.Round(atv.Fuel, 1), atv.Brake, AtvAt = $"{MathF.Round(atv.WorldPosition.x / 4) * 4},{MathF.Round(atv.WorldPosition.y / 4) * 4},{MathF.Round(atv.WorldPosition.z / 4) * 4}" };

