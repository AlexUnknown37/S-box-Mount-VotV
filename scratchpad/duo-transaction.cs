var scene=Game.ActiveScene;
var sync=Votv.VotvWorldSync.Find(scene);
var player=scene.GetAllComponents<PlayerController>().First(p=>!p.IsProxy);
var system=scene.GetAllComponents<Votv.VotvPlayerSystem>().First();
var f=System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
var inv=system.GetType().GetProperty("Inventory",f).GetValue(system);
var survival=system.GetType().GetProperty("Survival",f).GetValue(system);
System.Collections.Generic.IEnumerable<Votv.VotvItem> Carried()=> (System.Collections.Generic.IEnumerable<Votv.VotvItem>)inv.GetType().GetProperty("Carried").GetValue(inv);
Votv.VotvItem Item(string name) => Carried().SingleOrDefault(i => i.DisplayName == name);
async Task WaitFor(Func<bool> condition, string stage)
{
	for (var attempts=0; attempts<24; attempts++)
	{
		if (condition()) return;
		await Task.Delay(250,cancellationToken);
	}
	throw new Exception(stage+"; carried: "+string.Join(", ",Carried().Select(i=>i.DisplayName)));
}
async Task Stand(Vector3 at)
{
	player.WorldPosition=at;
	await Task.Delay(300,cancellationToken);
	for (var i=0; i<20 && !player.GroundObject.IsValid(); i++) await Task.Delay(150,cancellationToken);
	if (!player.GroundObject.IsValid()) throw new Exception($"Client player found no ground at {player.WorldPosition}: the host's world has no collision here");
	// Let the host see the landed position before it measures reach.
	await Task.Delay(500,cancellationToken);
}
var prop=scene.GetAllObjects(false).SingleOrDefault(g=>g.Name=="Duo remote target")
	?? throw new Exception("Remote target did not replicate");
var container=scene.GetAllComponents<Votv.VotvPropMeta>().SingleOrDefault(m=>m.DisplayName=="Duo stash")
	?? throw new Exception("Test container did not replicate");
await Stand(prop.WorldPosition+Vector3.Up*10);
sync.RequestCollect(prop.Id,1);
await WaitFor(()=>Item("Duo remote target")!=null,$"Initial pickup failed (distance {player.WorldPosition.Distance(prop.WorldPosition):0.0}, visible {prop.Active})");
var item=Item("Duo remote target");
var revision=container.ContainerRevision;
sync.RequestStorage(container.GameObject.Id,Guid.Empty,revision,item.InventoryId,-1);
sync.RequestStorage(container.GameObject.Id,Guid.Empty,revision,Guid.Empty,0);
await WaitFor(()=>container.ContainerRevision!=revision,"World stash revision did not change");
if (Item("Duo remote target")!=null || container.ContainerItems.Count!=1 || container.ContainerRevision!=revision+1)
	throw new Exception("World stash or stale revision guard failed");
sync.RequestStorage(container.GameObject.Id,Guid.Empty,container.ContainerRevision,Guid.Empty,0);
await WaitFor(()=>Item("Duo remote target")!=null,"Fresh world take failed");
item=Item("Duo remote target");
sync.RequestCollect(container.GameObject.Id,0);
await WaitFor(()=>Item("Duo stash")!=null,"Portable container pickup failed");
var bag=Item("Duo stash");
sync.RequestStorage(Guid.Empty,bag.InventoryId,bag.StorageRevision,item.InventoryId,-1);
await WaitFor(()=>bag.ContainerItems.Count==1,"Portable stash did not transfer the item");
if (Item("Duo remote target")!=null) throw new Exception("Portable stash duplicated the item");
sync.RequestStorage(Guid.Empty,bag.InventoryId,bag.StorageRevision,Guid.Empty,0);
await WaitFor(()=>Item("Duo remote target")!=null && bag.ContainerItems.Count==0,"Portable stash did not empty");
item=Item("Duo remote target");
sync.RequestDropItem(item.InventoryId,player.WorldPosition+Vector3.Forward*48,Rotation.Identity,Vector3.Zero);
sync.RequestDropItem(item.InventoryId,player.WorldPosition+Vector3.Forward*70,Rotation.Identity,Vector3.Zero);
await WaitFor(()=>Item("Duo remote target")==null && prop.Active,"Drop failed");
if (scene.GetAllObjects(false).Count(o=>o.Name=="Duo remote target")!=1)
	throw new Exception("Drop duplicated or lost the item");
await Stand(prop.WorldPosition+Vector3.Up*10);
sync.RequestCollect(prop.Id,1);
await WaitFor(()=>Item("Duo remote target")!=null,"Repeat pickup after drop failed");
item=Item("Duo remote target");
survival.GetType().GetMethod("SetStats",f).Invoke(survival,new object[]{73f,61f,52f});
await Task.Delay(1500,cancellationToken);
return new { WorldStash=true, PortableStash=true, StaleTakeRejected=true, RepeatedDropRejected=true, ItemForReconnect=item.InventoryId };