var scene=Game.ActiveScene;
var sync=Votv.VotvWorldSync.Find(scene);
var system=scene.GetAllComponents<Votv.VotvPlayerSystem>().First();
var f=System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
var prop=scene.GetAllObjects(false).First(g=>g.Name=="Duo race target");
var inv=system.GetType().GetProperty("Inventory",f).GetValue(system);
var carried=(System.Collections.Generic.IEnumerable<Votv.VotvItem>)inv.GetType().GetProperty("Carried").GetValue(inv);
var local=carried.Count(i=>i.DisplayName=="Duo race target");
var peers=(System.Collections.IDictionary)sync.GetType().GetProperty("Peers",f).GetValue(sync);
var remote=0;
foreach (var peer in peers.Values)
	remote+=((System.Collections.Generic.List<Votv.VotvItem>)peer.GetType().GetField("Items").GetValue(peer)).Count(i=>i.DisplayName=="Duo race target");
if (prop.Active || local+remote!=1) throw new Exception($"Race failed: active={prop.Active}, host={local}, client={remote}");
// Step aside: the client's next probe stands where this player is, and two overlapping players shove each other away.
if (Networking.IsHost)
{
	var atv=scene.GetAllComponents<Votv.VotvAtv>().First();
	scene.GetAllComponents<PlayerController>().First(p=>!p.IsProxy).WorldPosition=atv.WorldPosition+atv.WorldRotation.Backward*150+Vector3.Up*60;
}
return new { ExactlyOneWinner=true, Host=local, Client=remote, WorldHidden=!prop.Active };
