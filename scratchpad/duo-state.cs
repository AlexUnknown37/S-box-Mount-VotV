var scene = Game.ActiveScene;
var clock = scene?.GetAllComponents<Votv.VotvDayNight>().FirstOrDefault();
return new
{
	Ready = Networking.IsClient && !Networking.IsConnecting && scene?.GetAllComponents<PlayerController>().Any(p => !p.IsProxy) == true && scene.GetAllComponents<Votv.VotvAtv>().Any() && scene.GetAllComponents<Votv.VotvPlayerSystem>().Any(s => (Guid)s.GetType().GetProperty("RestoredPeerEpoch", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic).GetValue(s) != Guid.Empty),
	Host = Networking.IsHost, Client = Networking.IsClient, Connecting = Networking.IsConnecting,
	Scene = scene?.Name, Objects = scene?.GetAllObjects(true).Count(),
	Players = Networking.Connections.Select(p => new { p.Id, Steam = p.SteamId.ToString() }).ToArray(),
	Clock = clock == null ? "" : $"{clock.DayNumber}/{clock.Clock}",
	WorldSync = scene?.GetAllComponents<Votv.VotvWorldSync>().Count(),
	Props = scene?.GetAllComponents<Votv.VotvPropMeta>().Count()
};

