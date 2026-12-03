var scene=Game.ActiveScene;
var sync=Votv.VotvWorldSync.Find(scene);
var f=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
var peers=(System.Collections.IDictionary)sync.GetType().GetProperty("Peers",f).GetValue(sync);
var users=peers.Values.Cast<object>().Select(peer=>new {
	Items=((System.Collections.Generic.List<Votv.VotvItem>)peer.GetType().GetField("Items").GetValue(peer)).Select(i=>new {i.DisplayName,i.InventoryId,i.StorageRevision}),
});
var fixtures=scene.GetAllObjects(false).Where(g=>g.Name.StartsWith("Duo ")).Select(g=>new{g.Name,g.Id,g.Active,g.WorldPosition,
	Meta=g.GetComponent<Votv.VotvPropMeta>(true)?.ContainerItems}).ToArray();
var system=scene.GetAllComponents<Votv.VotvPlayerSystem>().First();
var inv=system.GetType().GetProperty("Inventory",f).GetValue(system);
var local=(System.Collections.Generic.IEnumerable<Votv.VotvItem>)inv.GetType().GetProperty("Carried").GetValue(inv);
return new {Local=local.Select(i=>i.DisplayName),Host=Networking.IsHost, Users=users, Fixtures=fixtures, Positions=scene.GetAllComponents<PlayerController>().Select(p=>p.WorldPosition).ToArray()};
