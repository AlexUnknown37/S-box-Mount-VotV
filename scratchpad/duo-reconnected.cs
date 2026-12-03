var scene=Game.ActiveScene;
var s=scene.GetAllComponents<Votv.VotvPlayerSystem>().First();
var f=System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
var inv=s.GetType().GetProperty("Inventory",f).GetValue(s);
var survival=s.GetType().GetProperty("Survival",f).GetValue(s);
var bar=(Votv.VotvItem[])inv.GetType().GetField("Hotbar").GetValue(inv);
var item=bar.SingleOrDefault(i=>i?.DisplayName=="Duo remote target");
// A map prop the host pocketed before this client joined must not reappear for the late joiner.
// A small food prop from the map itself: always pocketable, and the pick doesn't depend on whether it is hidden yet.
var pocket = scene.GetAllObjects(false).Where(g => g.Tags.Has("votv-placement") && g.GetComponent<Rigidbody>(true) is not null && g.GetComponent<Votv.VotvPropMeta>(true) is { CanCollect: true, Kind: Votv.VotvItemKind.Food }).OrderBy(g => g.Id).First();
if (pocket.Active) throw new Exception($"Late joiner still sees the pocketed map prop {pocket.Name}");
float Stat(string name)=>(float)survival.GetType().GetProperty(name).GetValue(survival);
if (item==null || Stat("Health")!=73 || Stat("Food")!=61 || Stat("Sleep")!=52)
	throw new Exception($"Peer restore incomplete: item={item?.DisplayName}, {Stat("Health")}/{Stat("Food")}/{Stat("Sleep")}");
return new { Reconnected=true, PocketedMapPropHidden=!pocket.Active, Steam=Connection.Local.SteamId.ToString(), Item=item.InventoryId, Slot=Array.IndexOf(bar,item), Health=Stat("Health"), Food=Stat("Food"), Sleep=Stat("Sleep") };
