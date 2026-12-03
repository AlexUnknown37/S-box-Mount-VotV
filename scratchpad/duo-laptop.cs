var scene=Game.ActiveScene;
var player=scene.GetAllComponents<PlayerController>().First(x=>!x.IsProxy);
var laptop=scene.GetAllComponents<Votv.VotvComputer>().Where(c=>c.Station=="PC")
	.OrderByDescending(c=>c.GameObject.Network.Active).First();
var flags=System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic;
void Click(Sandbox.UI.Panel button) => typeof(Sandbox.UI.Panel).GetMethod("DispatchEventImmediate",flags|System.Reflection.BindingFlags.Public).Invoke(button, new object[]{new Sandbox.UI.PanelEvent("onclick",button)});
var tabField=laptop.GetType().GetField("Tab",flags);
// Place the local player on the floor in front of the keyboard before asking for focus.
var stand=laptop.WorldPosition+laptop.WorldRotation.Right*70;
var floor=scene.Trace.Ray(stand+Vector3.Up*70,stand+Vector3.Down*130)
	.IgnoreGameObjectHierarchy(laptop.GameObject).IgnoreGameObjectHierarchy(player.GameObject)
	.WithoutTags("trigger","water").Run();
if (!floor.Hit || floor.Normal.z<.6f) throw new Exception($"No floor in front of laptop at {stand}");
player.WorldPosition=floor.HitPosition+Vector3.Up*4;
player.EyeAngles=Rotation.LookAt(laptop.WorldPosition-player.EyePosition,Vector3.Up).Angles();
await Task.Delay(750,cancellationToken);
if (player.EyePosition.Distance(laptop.WorldPosition)>200)
	throw new Exception($"Player did not settle near laptop: eye {player.EyePosition}, laptop {laptop.WorldPosition}");
if (!laptop.Press(new(){Source=player,Ray=player.EyeTransform.ForwardRay})) throw new Exception("Cannot open the laptop");
await Task.Delay(2500,cancellationToken);
System.Collections.Generic.IEnumerable<Sandbox.UI.Panel> Descendants(Sandbox.UI.Panel panel)
{
	yield return panel;
	foreach(var child in panel.Children)
		foreach(var item in Descendants(child)) yield return item;
}
var ids=new System.Collections.Generic.Dictionary<int,string>() { [0]="button_tab_upgrades",[1]="button_tab_signals",[2]="button_tab_email",[3]="button_tab_store",
	[4]="button_tab_adv",[5]="button_tab_cams",[7]="button_tab_pics",[8]="button_tab_comps",[10]="button_tab_floppy" };
Votv.UmgPanel FindUi()
{
	var panels=laptop.GameObject.Components.GetAll<WorldPanel>(FindMode.EverythingInSelfAndDescendants).ToArray();
	var ui=panels.Where(w=>w.Active && w.InteractionRange>0).Select(w=>w.GetPanel()).Where(p=>p!=null)
		.SelectMany(Descendants).OfType<Votv.UmgPanel>().FirstOrDefault(p=>p.Find(ids[0])!=null);
	if (ui!=null) return ui;
	var focused=laptop.GetType().GetProperty("Focused",flags).GetValue(laptop);
	throw new Exception($"No interactive laptop panel. Focused={focused}, eye={player.EyePosition}, laptop={laptop.WorldPosition}, panels={string.Join(",",panels.Select(w=>w.InteractionRange))}");
}
foreach (var (index,id) in ids)
{
	var button = FindUi().Find(id);
	Click(button);
	var timer = System.Diagnostics.Stopwatch.StartNew();
	while (true)
	{
		await Task.Delay(100,cancellationToken);
		var ui=FindUi();
		var selected=ids.Values.Where(name=>ui.Find(name).Style.BackgroundColor?.a>0).ToArray();
		if ((int)tabField.GetValue(laptop)==index && selected.SequenceEqual(new[]{id})) break;
		if (timer.Elapsed.TotalSeconds>5)
			throw new Exception($"Tab {tabField.GetValue(laptop)} with highlights [{string.Join(",",selected)}], expected {index} with {id}");
	}
}
var adv = FindUi().Find(ids[4]);
Click(adv);
await Task.Delay(200,cancellationToken);
Game.TakeScreenshot();
await Task.Delay(650,cancellationToken);
laptop.GetType().GetMethod("Close",flags).Invoke(laptop,null);
return new { MatchedTabs=ids.Count, Active="Advancements" };
