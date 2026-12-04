using System;

namespace Votv;

/// <summary>The floating action menu beside the crosshair, and physical grabbing of props and the ATV.</summary>
sealed class VotvInteract( VotvPlayerSystem system )
{
	const float Reach = 110;
	/// <summary>mainPlayer's hold: 50..150 cm from the eye (19.7 at the closest), 10 cm a wheel notch.</summary>
	const float HoldMin = 19.7f, HoldMax = 59, HoldStep = 3.9f;
	/// <summary>Throw speed times VotV mass (in·kg/s): camFwd·1000 / (max(m, 10) / 15) cm/s.</summary>
	const float ThrowPower = 5906;
	/// <summary>A heavy drag walks you after the held spot once it's 100 cm away, at up to twice the crawl.</summary>
	const float TetherSlack = 39.4f, TetherSpeed = 59.1f;
	/// <summary>How far behind the first solid surface a hotspot still wins: VotV's boxes sit flush with or sunk into their machine.</summary>
	const float HotspotDepth = 8;
	/// <summary>A hinged door's pull: top speed of the held spot, hardest acceleration, and the LMB shove.</summary>
	const float HingeSpeed = 180, HingeAccel = 2000, HingeShove = 80;
	/// <summary>
	/// A heavy drag: top speed of the held spot, its hardest acceleration at full strength, how high it may be lifted
	/// above where it was grabbed, the VotV mass (kg) still pulled at full strength, and where it's too heavy to budge.
	/// </summary>
	const float DragSpeed = 90, DragAccel = 900, DragLift = 6, DragFullMass = 120, TooHeavyMass = 180;
	/// <summary>Degrees an item turns per pixel of mouse while rotate (RMB) is held.</summary>
	const float RotateSpeed = .3f;
	const string CarryHint = "Hold RMB + Mouse: Rotate  ·  Wheel: Distance  ·  LMB: Throw  ·  R / E: Drop";

	public readonly List<(string Label, Action Run)> Menu = new();
	public string Title { get; private set; }
	public int Selected { get; private set; }
	public bool Grabbing => grabbed.IsValid();
	/// <summary>The body in the hands (or being dragged), or null.</summary>
	internal Rigidbody Held => grabbed;
	/// <summary>The VotV mass of a prop being heavy-dragged (0 otherwise): VotvMovement slows to a crawl under it.</summary>
	public float DragMass => Grabbing && grabbedHeavy ? grabMass : 0;

	GameObject aimed;

	Rigidbody grabbed;
	bool grabbedAtv, grabbedHinge, grabbedHeavy, grabbedPile, rotating, rotateArmed;
	/// <summary>VotV mass of what's held (list_props massMultiply_ included), and the drag's yaw from the mouse (degrees).</summary>
	float grabDistance, grabMass, dragSpin, dragBaseZ;
	Angles lockedLook;
	TimeSince sinceHint;
	/// <summary>Grabbed point in body space (the ATV is pulled by it; props are carried by their mass centre).</summary>
	Vector3 grabLocal;
	Rotation grabRotation;
	TimeSince sinceGrab, nearHold, sincePull;

	PlayerController Player => system.Player;
	Scene Scene => system.Scene;

	sealed class Target
	{
		public GameObject Object;
		public VotvPropMeta Meta;
		public VotvAtv Atv;
		public Component.IPressable Pressable;
		public Rigidbody Body;
		public Vector3 Point;
		/// <summary>A pinned plank or vent (no prop data, no body) that its tool opens: <see cref="VotvBreakable.OpensWith"/>.</summary>
		public VotvBreakable Pinned;
	}

	public void Reset()
	{
		Release();
		Menu.Clear();
		aimed = null;
		if ( Player.IsValid() && system.IsVotvMode ) Player.StopPressing();
	}

	public void Update( bool free )
	{
		VotvShared.IsHeldBody = b => Grabbing && grabbed == b;
		HoldPress();
		system.Tools.HandInput( free && !system.Movement.Seated && !Grabbing );
		if ( !free || system.Movement.Seated )
		{
			if ( system.Movement.Seated ) Release();
			rotating = false;
			Menu.Clear();
			return;
		}

		var held = system.Inventory.Equipped;
		var target = Grabbing ? null : Find();
		BuildMenu( target );

		var wheel = Input.MouseWheel.y;
		if ( Grabbing )
		{
			if ( wheel != 0 && !grabbedHeavy ) grabDistance = grabbedAtv || grabbedHinge
				? Math.Clamp( grabDistance + MathF.Sign( wheel ) * 6, 30, 100 )
				: Math.Clamp( grabDistance + MathF.Sign( wheel ) * HoldStep, HoldMin, HoldMax );
			Input.MouseWheel = default;
			// VotV's list_keybinds: fire (LMB) throws, drop (R) lets go, rotate (RMB) is held to turn it with the mouse.
			// The RMB press that grabbed must come up first, so it doesn't start turning at once. E lets go as well.
			if ( !Input.Down( "attack2" ) ) rotateArmed = true;
			Rotate( rotateArmed && Input.Down( "attack2" ) );
			if ( Input.Pressed( "attack1" ) ) Throw();
			else if ( Input.Pressed( "use" ) && sinceGrab > .2f )
			{
				// VotV's cord release (E) tries to plug into the outlet aimed at or right there.
				var cord = grabbed.GetComponent<VotvPowerCord>();
				Release();
				cord?.Released( Player.EyeTransform.ForwardRay );
			}
			else if ( Input.Keyboard.Pressed( "r" ) ) Release();
			else if ( sinceHint > 2.5f ) ShowGrabHint();
			return;
		}

		// While use is held on something, the wheel belongs to it (desk knobs read it in HoldPress above).
		var pressing = Player.Pressed.IsValid() && Input.Down( "use" );
		// Otherwise a thrown hook or an aimed tether reels with the wheel, so it gets first call on it.
		if ( wheel != 0 && !pressing && !system.Tools.Wheel( wheel ) && Menu.Count > 0 )
			Selected = (Selected - MathF.Sign( wheel ) + Menu.Count) % Menu.Count;
		if ( wheel != 0 ) Input.MouseWheel = default;

		if ( Menu.Count > 0 && Input.Pressed( "use" ) && !system.Movement.JustStood )
		{
			Menu[Math.Clamp( Selected, 0, Menu.Count - 1 )].Run();
			return;
		}

		if ( Input.Keyboard.Pressed( "r" ) )
		{
			if ( !system.Tools.Cancel() && held != null ) system.Tools.Unequip();
		}
		else if ( Input.Keyboard.Pressed( "g" ) && held != null ) system.Inventory.Drop( held );
		else if ( Input.Pressed( "attack1" ) && held != null ) system.Tools.Primary();
		else if ( Input.Pressed( "attack2" ) )
		{
			// A thrown hook takes RMB (second end or retract); otherwise RMB grabs what's there, else uses what's in hand.
			if ( held?.Kind == VotvItemKind.Hook && system.Tools.HookSecondary() ) return;
			// The hammer pulls nails with RMB, and never drives one with it.
			if ( held?.Kind == VotvItemKind.Hammer && system.Tools.Unnail() ) return;
			if ( HeapOf( target?.Object ) is { } heap ) PullTrash( heap );
			else if ( target != null && CanGrab( target ) ) Grab( target );
			// Not the hook: its throw is charged with LMB.
			else if ( held != null && held.Kind is not (VotvItemKind.Hammer or VotvItemKind.Hook) ) system.Tools.Primary();
		}
	}

	/// <summary>Engine pressing is off in VotV mode, so buttons that care about being held are fed from here.</summary>
	void HoldPress()
	{
		if ( !Player.IsValid() || Player.EnablePressing || !Player.Pressed.IsValid() ) return;
		var keep = Input.Down( "use" ) && !system.ModalOpen && Player.Pressed is Component.IPressable pressable
			&& Player.EyePosition.Distance( Player.Pressed.WorldPosition ) < 200 && pressable.Pressing( PressEvent() );
		if ( !keep ) Player.StopPressing();
	}

	Component.IPressable.Event PressEvent() => new() { Source = Player, Ray = Player.EyeTransform.ForwardRay };

	// ---------------------------------------------------------------- targeting

	Target Find()
	{
		var eye = Player.EyeTransform;
		var press = PressEvent();
		Target around = null, heap = null;
		// Widen on a miss so small things aren't fiddly to aim at.
		for ( var radius = 0f; radius <= 4; radius += 2 )
		{
			var hits = Scene.Trace.Ray( eye.Position, eye.Position + eye.Forward * Reach ).Radius( radius )
				.IgnoreGameObjectHierarchy( Player.GameObject ).HitTriggers().RunAll().OrderBy( h => h.Distance ).ToList();
			if ( Hotspot( hits, press ) is { } spot )
			{
				// A use box riding a loose prop (the microwave's "Box") leaves RMB grabbing that prop: VotV's grab trace skips use boxes.
				var body = spot.Control.GameObject.GetComponentInParent<Rigidbody>();
				if ( !body.IsValid() || body.GameObject.GetComponentInParent<PlayerController>() != null ) body = null;
				return new Target { Object = spot.Control.GameObject, Pressable = (Component.IPressable)spot.Control, Point = spot.Point,
					Body = body, Meta = body?.GetComponent<VotvPropMeta>() };
			}
			foreach ( var hit in hits )
			{
				var go = hit.Collider?.GameObject ?? hit.GameObject;
				if ( !go.IsValid() ) continue;
				if ( IsHotspot( hit ) )
				{
					// One we're standing inside is only offered when there's nothing else to aim at.
					if ( hit.StartedSolid && around == null && Pressable( go, press, null ) is { } inside )
						around = new Target { Object = inside.GameObject, Pressable = (Component.IPressable)inside, Point = hit.HitPosition };
					continue;
				}
				var target = Describe( go, hit );
				if ( target != null )
				{
					// A trash heap's walk-through box mustn't hide the loose thing lying in or behind it.
					if ( HeapOf( target.Object ) != null ) { heap ??= target; continue; }
					return heap == null || target.Body.IsValid() ? target : heap;
				}
				if ( hit.Collider?.IsTrigger != true ) break;
			}
			if ( heap != null ) return heap;
		}
		return around;
	}

	static bool IsHotspot( SceneTraceResult hit )
		=> hit.Collider is { IsTrigger: true } collider && collider.GameObject.Tags.Has( "votv-usable" );

	static Component Pressable( GameObject go, Component.IPressable.Event press, Func<Component, bool> accept )
		=> go.Components.GetAll<Component.IPressable>( FindMode.EnabledInSelf | FindMode.InAncestors )
			.FirstOrDefault( p => p is Component c && (accept == null || accept( c )) && p.CanPress( press ) ) as Component;

	/// <summary>
	/// The "votv-usable" activation box along the aim, even a little inside its machine's collision. A loose thing or a
	/// door leaf in front of it still wins, unless the box rides on that very body. <paramref name="hits"/> go near to far.
	/// shortcut: a static wall thinner than <see cref="HotspotDepth"/> doesn't block; compare hierarchies if one ever matters.
	/// </summary>
	internal static (Component Control, Vector3 Point)? Hotspot( IEnumerable<SceneTraceResult> hits, Component.IPressable.Event press,
		Func<Component, bool> accept = null )
	{
		var surface = float.MaxValue;
		GameObject blocker = null;
		foreach ( var hit in hits )
		{
			if ( hit.Distance > surface + HotspotDepth ) break;
			var go = hit.Collider?.GameObject ?? hit.GameObject;
			if ( !go.IsValid() ) continue;
			if ( hit.Collider?.IsTrigger != true )
			{
				if ( surface < float.MaxValue ) continue;
				surface = hit.Distance;
				var body = go.GetComponentInParent<Rigidbody>();
				blocker = body.IsValid() ? body.GameObject : VotvInventory.IsHinged( go ) ? go : null;
				continue;
			}
			if ( !IsHotspot( hit ) || hit.StartedSolid ) continue;
			if ( blocker != null && hit.Distance > surface + .5f && go != blocker && !blocker.IsDescendant( go ) ) continue;
			if ( Pressable( go, press, accept ) is { } control ) return (control, hit.HitPosition);
		}
		return null;
	}

	Target Describe( GameObject go, SceneTraceResult hit )
	{
		var target = new Target { Point = hit.HitPosition };
		var atv = go.GetComponentInParent<VotvAtv>();
		if ( atv.IsValid() )
		{
			// A trunk, radio or other usable thing riding on the ATV keeps its own menu.
			var part = go.GetComponentInParent<VotvPropMeta>();
			if ( (!part.IsValid() || part.GameObject == atv.GameObject) && (go == atv.GameObject || go.GetComponent<Component.IPressable>() == null) )
			{
				target.Atv = atv;
				target.Object = atv.GameObject;
				target.Body = atv.GetComponent<Rigidbody>();
				return target;
			}
		}

		var press = PressEvent();
		target.Pressable = go.Components.GetAll<Component.IPressable>( FindMode.EnabledInSelf | FindMode.InAncestors )
			.FirstOrDefault( p => p.CanPress( press ) );
		target.Meta = go.GetComponentInParent<VotvPropMeta>();
		var body = hit.Component as Rigidbody ?? go.GetComponentInParent<Rigidbody>();
		if ( body.IsValid() && body.GameObject.GetComponentInParent<PlayerController>() == null ) target.Body = body;

		if ( target.Meta.IsValid() ) target.Object = target.Meta.GameObject;
		else if ( target.Body.IsValid() ) target.Object = target.Body.GameObject;
		else if ( target.Pressable is null && go.Components.Get<VotvBreakable>( FindMode.EverythingInSelfAndAncestors ) is { Broken: false, OpensWith: not VotvItemKind.Generic } pinned )
		{
			target.Pinned = pinned;
			target.Object = pinned.GameObject;
		}
		else if ( target.Pressable is Component component ) target.Object = component.GameObject;
		return target.Object.IsValid() ? target : null;
	}

	void BuildMenu( Target target )
	{
		var previous = aimed;
		aimed = target?.Object;
		Menu.Clear();
		if ( target == null ) return;
		if ( aimed != previous ) Selected = 0;
		var go = target.Object;

		if ( HeapOf( go ) is { } heap )
		{
			Title = $"{(string.IsNullOrWhiteSpace( heap.DisplayName ) ? "Trash heap" : heap.DisplayName)}  ·  RMB: Grab trash";
			Menu.Add( ("Search trash", () => PullTrash( heap )) );
		}
		else if ( target.Atv.IsValid() )
		{
			Title = "ATV";
			var chair = target.Atv.GetComponent<BaseChair>();
			if ( chair.IsValid() && !chair.IsOccupied ) Menu.Add( ("Ride", () => Press( chair )) );
			if ( CanGrab( target ) ) Menu.Add( ("Grab / Pull", () => Grab( target )) );
			if ( chair?.IsOccupied != true )
			{
				// An overturned ATV offers righting first.
				var flip = ("Flip Upright", (Action)(() => Flip( target.Atv )));
				if ( target.Atv.WorldRotation.Up.z < .5f ) Menu.Insert( 0, flip );
				else Menu.Add( flip );
			}
			Menu.Add( ("Open Trunk", () => VotvContainerUi.Open( system, Trunk( target.Atv ) )) );
			if ( system.Inventory.Equipped?.Kind == VotvItemKind.GasCan )
				Menu.Insert( 0, ("Pour gas", () => system.Tools.FuelAtv( target.Point )) );
		}
		else if ( target.Body.IsValid() && VotvInventory.IsHinged( target.Body.GameObject ) )
		{
			Title = VotvInventory.Name( target.Body.GameObject );
			if ( CanGrab( target ) ) Menu.Add( ("Pull / Open", () => Grab( target )) );
			if ( target.Pressable is Component fitted )
			{
				var tooltip = target.Pressable.GetTooltip( PressEvent() );
				Menu.Add( (string.IsNullOrWhiteSpace( tooltip?.Title ) ? "Use" : tooltip.Value.Title, () => Press( fitted )) );
			}
		}
		else if ( target.Pinned.IsValid() )
		{
			var tool = target.Pinned.OpensWith;
			var wrench = tool == VotvItemKind.Wrench;
			Title = wrench ? "VENT" : "NAILED PLANK";
			if ( system.Inventory.Equipped?.Kind == tool ) Menu.Add( (wrench ? "Unscrew (wrench)" : "Pry off (crowbar)", () => system.Tools.Open( target.Pinned, target.Point )) );
			else Menu.Add( (wrench ? "Needs a wrench (or smash it)" : "Needs a crowbar (or smash it)", () => system.Toast( wrench
				? "Hold a wrench to unscrew it, or bash it open with a tool." : "Hold a crowbar to pry it off, or whack it with a tool." )) );
		}
		else if ( go.Components.Get<IVotvRobot>( FindMode.EnabledInSelf | FindMode.InAncestors ) is { } robot )
		{
			Title = robot.MenuTitle;
			robot.AddMenu( Menu );
		}
		else if ( target.Pressable is Component control && control.GetType().FullName?.StartsWith( "Votv.", StringComparison.Ordinal ) == true && control is not VotvPropUse )
		{
			// VotV's own controls (desk, panels, slots, doors, switches): their tooltip names the E action.
			var tooltip = target.Pressable.GetTooltip( PressEvent() );
			var name = string.IsNullOrWhiteSpace( tooltip?.Title ) ? VotvItem.PrettyName( go.Name ) : tooltip.Value.Title;
			Title = string.IsNullOrWhiteSpace( tooltip?.Description ) ? "USE" : tooltip.Value.Description;
			// Cameras show their name and state; tower panels and the tape recorder their name with the readout.
			if ( control is VotvSecurityCamera cam )
				Title = $"{cam.CamName}  ·  {cam.Info.Label}  ·  {(cam.Active ? "ACTIVE" : "OFF")}{(cam.IrOn ? "  ·  IR" : "")}{(cam.FlashlightOn ? "  ·  Light" : "")}{(VotvSecurityCamera.Watched == cam ? "  ·  On laptop" : "")}";
			else if ( control is VotvTowerPanel or VotvTapeUnit && tooltip is { } tip ) Title = $"{tip.Title}  ·  {tip.Description}";
			Menu.Add( (name, () => Press( control )) );
			// A control that is itself a loose prop, or rides one, can still be moved and picked up.
			if ( target.Body.IsValid() && target.Body.GameObject != control.GameObject )
			{
				if ( CanGrab( target ) ) Menu.Add( (GrabLabel( target.Body.GameObject ), () => Grab( target )) );
			}
			else if ( target.Meta.IsValid() && target.Meta.GameObject == control.GameObject )
			{
				if ( CanGrab( target ) ) Menu.Add( (GrabLabel( go ), () => Grab( target )) );
				if ( VotvInventory.CanHold( go ) ) Menu.Add( ("Hold", () => HoldItem( go )) );
				if ( VotvInventory.CanCollect( go ) ) Menu.Add( ("Collect", () => system.Inventory.Collect( go )) );
			}
		}
		else
		{
			var meta = target.Meta;
			// World fixtures (doors, keypads, desk knobs, seats) only get Use.
			var prop = meta.IsValid() || (target.Body.IsValid() && target.Pressable == null && go.GetComponent<BaseInventoryItem>() == null);
			if ( prop )
			{
				Title = VotvInventory.Name( go );
				var kind = meta.IsValid() ? meta.Kind : VotvItem.InferKind( go.Name, VotvInventory.ModelOf( go )?.ResourcePath );
				var grab = CanGrab( target );
				// VotV's two rules (ActorRules.PropRules): the hand wants canHold_, the pockets canCollect_; neither takes heavy_.
				var hold = VotvInventory.CanHold( go );
				var collect = VotvInventory.CanCollect( go );
				var medical = VotvSurvival.Medical( meta?.PropId, meta?.ActorClass );
				var medkit = medical != null;
				var food = !medkit && VotvSurvival.Edible( kind, meta?.PropId, meta?.ActorClass );
				// A store-bought Kerfur box unpacks into the robot.
				if ( VotvRobots.DeployKind( meta?.PropId ) is { } boxed )
					Menu.Add( (boxed.Omega ?"Activate Kerfur-Omega" : "Deploy Kerfur", () => VotvRobots.Deploy( go )) );
				if ( kind == VotvItemKind.Paper )
					Menu.Add( ("Read", () =>
					{
						var paper = VotvInventory.EnsureMeta( go );
						VotvPaperUi.Open( system, paper.NoteTitle ?? paper.DisplayName, paper.NoteText );
					}) );
				// A sealed SUPPLIES box can be carried but only smashed open.
				var locked = meta.IsValid() && meta.ContainerLocked;
				if ( locked )
					Menu.Add( ("Locked crate (smash with crowbar)", () => system.Toast( "It's sealed. Smash it open with a crowbar." )) );
				else if ( kind == VotvItemKind.Container )
					Menu.Add( ("Open", () => VotvContainerUi.Open( system, VotvInventory.EnsureMeta( go ) )) );
				else if ( medkit )
					Menu.Add( (medical == VotvSurvival.MedkitPack ? "Unpack medkit"
						: medical == VotvSurvival.SleepPills ? "Take pills"
						: medical == VotvSurvival.VaccineShot ? "Inject vaccine"
						: medical == VotvSurvival.CancerMeds ? "Take meds" : "Heal wounds", () => system.Survival.Heal( go )) );
				else if ( food )
					Menu.Add( FoodAction( go, meta ) );
				if ( VotvEquipment.IsWearable( meta?.PropId, meta?.ActorClass, Title ) && collect )
				Menu.Add( ("Equip", () => system.Inventory.CollectFor( go, 2 )) );
				if ( medkit || food ) Title += Notes( meta, medical );
				Title += ItemNotes( go, meta, kind );
				// A container is held like any prop when list_props lets it be (canHold_, not heavy_: the suitcase yes, bins no).
				if ( kind != VotvItemKind.Paper && hold ) Menu.Add( (kind == VotvItemKind.Poster ? "Take" : "Hold", () => HoldItem( go )) );
				if ( grab ) Menu.Add( (GrabLabel( go ), () => Grab( target )) );
				if ( kind == VotvItemKind.Paper && hold ) Menu.Add( ("Hold", () => HoldItem( go )) );
				if ( collect ) Menu.Add( ("Collect", () => system.Inventory.Collect( go )) );
				if ( !locked && !food && !medkit && kind is not (VotvItemKind.Paper or VotvItemKind.Container) && (hold || target.Pressable != null) )
					Menu.Add( ("Use", () =>
					{
						if ( target.Pressable is Component pressable ) Press( pressable );
						else system.Inventory.CollectFor( go, 3 );
					}) );
			}
			else if ( target.Pressable is Component component )
			{
				var tooltip = target.Pressable.GetTooltip( PressEvent() );
				Title = string.IsNullOrWhiteSpace( tooltip?.Title ) ? VotvItem.PrettyName( go.Name ) : tooltip.Value.Title;
				Menu.Add( ("Use", () => Press( component )) );
			}
		}
		Selected = Menu.Count == 0 ? 0 : Math.Clamp( Selected, 0, Menu.Count - 1 );
	}

	/// <summary>The first row on food: open it, take a shrimp, or eat.</summary>
	(string, Action) FoodAction( GameObject go, VotvPropMeta meta )
	{
		var id = meta?.PropId;
		var cls = meta?.ActorClass;
		if ( VotvSurvival.IsSealed( id, cls, meta ) )
			return (VotvSurvival.Family( id, cls ) switch { "can" => "Open can (needs tool)", "pizza" => "Open box", _ => "Open bottle" },
				() => system.Tools.OpenFood( go ));
		if ( VotvSurvival.IsShrimpPack( id, cls ) ) return ("Take shrimp", () => system.Tools.EatWorld( go ));
		var bites = meta.IsValid() && meta.UsesLeft > 0 ? meta.UsesLeft : 0;
		var mre = meta.IsValid() && VotvTools.Mre( id, cls ) is not null;
		return (mre ? "Unpack MRE" : bites > 0 ? $"Eat ({bites} left)" : "Eat", () => system.Tools.EatWorld( go ));
	}

	/// <summary>mainPlayer.lookAt's hover lines for food and medicine.</summary>
	static string Notes( VotvPropMeta meta, float? medical )
	{
		if ( medical != null ) return medical == VotvSurvival.MedkitPack ? "  ·  First aid" : "  ·  Heal wounds";
		if ( !meta.IsValid() ) return "";
		var notes = "";
		var bites = VotvSurvival.BitesFor( meta.PropId, meta.DisplayName, meta.ActorClass );
		if ( VotvSurvival.IsSealed( meta.PropId, meta.ActorClass, meta ) ) notes += "  ·  Sealed";
		else if ( bites > 1 && VotvTools.Mre( meta.PropId, meta.ActorClass ) is null ) notes += $"  ·  Uses: {(meta.UsesLeft > 0 ? meta.UsesLeft : bites)}";
		if ( meta.Temperature > 303 ) notes += "  ·  Warm";
		else if ( meta.Temperature <= 273 ) notes += "  ·  Frozen";
		return notes;
	}

	/// <summary>Hover lines for floppies (tier, stored blocks, read-writes), log tapes (recorded %) and fuses (live or burnt).</summary>
	static string ItemNotes( GameObject go, VotvPropMeta meta, VotvItemKind kind ) => kind switch
	{
		VotvItemKind.Floppy when go.GetComponent<VotvFloppy>() is { } disc =>
			$"  ·  {(disc.IsZip ? "ZIP" : disc.Tier)}  ·  {disc.Entries.Count} stored  ·  {disc.Remaining} read-writes left",
		VotvItemKind.LogTape when meta.IsValid() => $"  ·  Recorded {Math.Clamp( meta.UsesLeft, 0, 100 )}%",
		VotvItemKind.Fuse when meta.IsValid() => meta.PropId == "fuse_0" ? "  ·  Burnt (deconstruct only)" : "  ·  Live: fits a tower panel",
		_ => ""
	};

	static VotvPropMeta HeapOf( GameObject go )
		=> go.IsValid() && go.Components.Get<VotvPropMeta>( FindMode.EnabledInSelf | FindMode.InAncestors ) is { Kind: VotvItemKind.TrashHeap } heap
			? heap : null;

	void PullTrash( VotvPropMeta heap ) => VotvShared.PullTrashHeap?.Invoke( heap.GameObject, Player );

	void Press( Component component )
	{
		if ( component.IsValid() ) Player.StartPressing( component );
	}

	void HoldItem( GameObject go ) => system.Inventory.Hold( go );

	/// <summary>The ATV's trunk: a container riding on it, or one made on first opening (on each machine).</summary>
	internal static VotvPropMeta Trunk( VotvAtv atv )
	{
		var trunk = atv.GameObject.Components.GetAll<VotvPropMeta>( FindMode.EnabledInSelfAndDescendants )
			.FirstOrDefault( m => m.Kind == VotvItemKind.Container );
		if ( trunk.IsValid() ) return trunk;
		var go = new GameObject( atv.GameObject, true, "ATV trunk" );
		trunk = go.AddComponent<VotvPropMeta>();
		trunk.DisplayName = "ATV Trunk";
		trunk.Kind = VotvItemKind.Container;
		trunk.ContainerCapacity = 150;
		trunk.CanCollect = false;
		return trunk;
	}

	/// <summary>The host rights it, so this works the same for the host and for clients.</summary>
	void Flip( VotvAtv atv )
	{
		if ( !atv.IsValid() ) return;
		Release();
		atv.RequestFlipOrPull( atv.WorldPosition, true );
	}

	// ---------------------------------------------------------------- grabbing

	/// <summary>Forces only act on bodies this machine simulates; ask for ownership of the rest.</summary>
	internal static bool Own( Rigidbody body ) => !body.IsProxy || body.Network.TakeOwnership();

	bool CanGrab( Target target )
	{
		if ( Player.GroundObject.IsValid() && Player.GroundObject == target.Object ) return false;
		// The host drags the ATV for us (VotvAtv.RequestFlipOrPull), so it needn't be ours.
		if ( target.Atv.IsValid() ) return target.Body.IsValid();
		// Only the host can give a bodyless collectable a body (VotvInventory.MakeDynamic), so don't offer clients a dead Grab.
		if ( !Networking.IsHost && !target.Body.IsValid() ) return false;
		// A settled trash pile is frozen; grabbing thaws it.
		if ( target.Meta.IsValid() && target.Meta.Kind == VotvItemKind.GarbagePile && target.Body.IsValid() ) return true;
		// A reeled-in plug is placed, not simulated, until taken; one in an outlet is unplugged with E first.
		if ( target.Body.IsValid() && target.Object.GetComponent<VotvPowerCord>() is { } cord ) return !cord.IsPluggedIn;
		// A drive in a slot is pulled out first (its use); the host froze its body, which a client's copy doesn't show.
		if ( target.Object.GetComponent<VotvComputer>() is { Docked: true } ) return false;
		// Any loose body can be taken hold of; a heavy one is only dragged, and weakly the heavier it is.
		if ( target.Body.IsValid() ) return target.Body.MotionEnabled;
		// A bodyless prop the map let go of (a frozen or wall-stuck one): VotV grabs anything not @static, whatever its
		// canHold_ / canCollect_ (ActorRules.PropRules). A wall poster is only a decal: it comes off into the hand, never as a body.
		return target.Meta.IsValid() && target.Meta.Kind != VotvItemKind.Poster && VotvInventory.Free( target.Object );
	}

	static string GrabLabel( GameObject go ) => VotvInventory.IsHeavy( go ) ? "Drag (heavy)" : "Grab";

	void Grab( Target target )
	{
		if ( !target.Object.IsValid() ) return;
		var body = target.Body.IsValid() ? target.Body : Networking.IsHost ? VotvInventory.MakeDynamic( target.Object, target.Meta?.Weight ?? 1 ) : null;
		var pile = target.Meta.IsValid() && target.Meta.Kind == VotvItemKind.GarbagePile;
		// Before taking ownership, so the host turns the mound into its ball.
		if ( pile ) VotvShared.ThawPile?.Invoke( target.Object );
		if ( !body.IsValid() || (!target.Atv.IsValid() && !Own( body )) ) return;
		body.GetComponent<VotvPowerCord>()?.BeginHold();
		body.GetComponent<VotvMannequin>()?.BeginCarry();
		if ( body.GetComponent<VotvHingeDoor>() is { } hingeDoor )
		{
			if ( hingeDoor.Locked ) { VotvAudio.PlayNetworked( "/Game/audio/effects/door1_locked", target.Point, 0.5f ); return; }
			hingeDoor.BeginGrab();
		}
		grabbed = body;
		grabbedPile = pile;
		grabbedAtv = target.Atv.IsValid();
		grabbedHinge = !grabbedAtv && VotvInventory.IsHinged( body.GameObject );
		grabbedHeavy = !grabbedAtv && !grabbedHinge && VotvInventory.IsHeavy( body.GameObject );
		grabMass = grabbedAtv || grabbedHinge ? body.Mass : MathF.Max( 1, VotvInventory.VotvMass( body.GameObject ) );
		if ( !grabbedAtv ) VotvPhysicsAudio.Attach( body );
		var eye = Player.EyeTransform;
		// A carried prop is held by its mass centre, as far off as it was; a drag by the grabbed spot.
		var held = !grabbedHeavy && body.PhysicsBody.IsValid() ? body.PhysicsBody.MassCenter : target.Point;
		grabDistance = grabbedAtv || grabbedHinge
			? Math.Clamp( eye.Position.Distance( target.Point ), grabbedAtv ? 55 : 40, 90 )
			: pile ? Math.Clamp( eye.Position.Distance( target.Point ), 34f, 48f )
			: Math.Clamp( eye.Position.Distance( held ), HoldMin, HoldMax );
		grabLocal = body.WorldTransform.PointToLocal( target.Point );
		grabRotation = Rotation.FromYaw( eye.Rotation.Yaw() ).Inverse * body.WorldRotation;
		dragBaseZ = target.Point.z;
		dragSpin = 0;
		rotating = rotateArmed = false;
		sinceGrab = 0;
		nearHold = 0;
		body.Sleeping = false;
		Menu.Clear();
		// mainPlayer pickupObject (MP@99610..100337): the physmat's soft sound at half volume; none for VotV's default row.
		VotvAudio.PlayNetworked( VotvModel.PhysSound( VotvInventory.ModelOf( body.GameObject ) ).Soft, target.Point, .5f, 1, 700, VotvAudio.DefaultAttenuation );
		ShowGrabHint();
	}

	void ShowGrabHint()
	{
		sinceHint = 0;
		if ( grabbedAtv || grabbedHinge ) return;
		system.Toast( !grabbedHeavy ? CarryHint
			: grabMass > TooHeavyMass ? "Too heavy! It barely budges  ·  R / E: Let go"
			: "Dragging (heavy)  ·  Hold RMB + Mouse: Turn  ·  R / E: Let go" );
	}

	public void Release()
	{
		var body = grabbed;
		grabbed = null;
		if ( body.IsValid() && !body.IsProxy && !Networking.IsHost
			&& (body.GetComponent<VotvMannequin>() is not null
				|| VotvMannequin.IsStandingProp( body.GetComponent<VotvPropMeta>()?.ActorClass )) )
			body.Network.DropOwnership();
		rotating = false;
	}

	/// <summary>
	/// VotV's rotate (RMB held): the look stays put while the mouse turns the carried thing in yaw and pitch about the
	/// view, or yaws a dragged one (mainPlayer turns its heavy pull joint with mouse X).
	/// </summary>
	void Rotate( bool on )
	{
		on &= !grabbedAtv && !grabbedHinge;
		if ( on && !rotating ) lockedLook = Player.EyeAngles;
		rotating = on;
		if ( !on ) return;
		var mouse = Input.MouseDelta;
		// Whether the controller has looked yet this frame or not, the view ends up where rotating began.
		Input.AnalogLook = default;
		Player.EyeAngles = lockedLook;
		if ( grabbedHeavy )
		{
			// Heavy furniture turns slowly: scale mouse input by mass so a 100 kg fridge or crate resists rotation.
			var massScale = Math.Clamp( DragFullMass / MathF.Max( grabMass, DragFullMass ), .12f, .55f );
			dragSpin = Math.Clamp( dragSpin - mouse.x * RotateSpeed * massScale, -35f, 35f );
			return;
		}
		var view = lockedLook.ToRotation();
		var heading = Rotation.FromYaw( view.Yaw() );
		var world = Rotation.FromAxis( Vector3.Up, -mouse.x * RotateSpeed ) * Rotation.FromAxis( view.Right, mouse.y * RotateSpeed )
			* heading * grabRotation;
		grabRotation = heading.Inverse * world;
	}

	void Throw()
	{
		var body = grabbed;
		if ( grabbedAtv || grabbedHeavy || !body.IsValid() ) { Release(); return; }
		if ( grabbedHinge )
		{
			// A shove at the held spot, which slams it.
			body.ApplyImpulseAt( body.WorldTransform.PointToWorld( grabLocal ), Player.EyeTransform.Forward * HingeShove * body.Mass );
			Release();
			return;
		}
		// Heavy things leave the hands slower and tumble less: up to 10 kg flies at 591 in/s, 30 kg at 197.
		var mass = MathF.Max( grabMass, 10 );
		body.Velocity = Player.EyeTransform.Forward * (ThrowPower / mass) + Player.Velocity;
		body.AngularVelocity = Vector3.Random.Normal * (Random.Shared.Float( 100, 300 ).DegreeToRadian() / (mass / 15));
		Release();
	}

	public void FixedUpdate()
	{
		if ( !Grabbing ) return;
		// A client's pile stays frozen until the host's thaw arrives.
		if ( grabbedPile && grabbed.Active && !grabbed.MotionEnabled && sinceGrab < 1 ) return;
		if ( !system.IsVotvMode || !Player.IsValid() || !grabbed.Active || Player.GroundObject == grabbed.GameObject
			|| (!grabbedAtv && (grabbed.IsProxy || !grabbed.MotionEnabled || !grabbed.PhysicsBody.IsValid())) )
		{
			Release();
			return;
		}
		// A carried plug snaps into a free outlet in reach (or springs back when pulled too far); either way it leaves the hand.
		if ( !grabbedAtv && grabbed.GetComponent<VotvPowerCord>() is { } cord && cord.WhileHeld() )
		{
			Release();
			return;
		}
		// prop_swinger close(): once pushed back into its latch, drop the player's grab too.
		if ( grabbedHinge && grabbed.GetComponent<VotvHingeDoor>() is { IsLatched: true } )
		{
			Release();
			return;
		}
		var eye = Player.EyeTransform;
		var hand = eye.Position + eye.Forward * grabDistance;

		if ( grabbedAtv )
		{
			// The host pulls the mass centre to where the grabbed spot puts it, flat so towing can't tip it.
			var mass = grabbed.PhysicsBody.IsValid() ? grabbed.PhysicsBody.MassCenter : grabbed.WorldPosition;
			var point = grabbed.WorldTransform.PointToWorld( grabLocal );
			if ( (hand - point).WithZ( 0 ).Length > 170 ) { Release(); return; }
			if ( sincePull < .1f || grabbed.GetComponent<VotvAtv>() is not { } atv ) return;
			sincePull = 0;
			atv.RequestFlipOrPull( (hand - (point - mass)).WithZ( mass.z ), false );
			return;
		}

		if ( grabbedHeavy )
		{
			Drag( hand );
			return;
		}

		// A door is pulled by the spot that was grabbed, everything else carried by its mass centre.
		var center = grabbedHinge ? grabbed.WorldTransform.PointToWorld( grabLocal ) : grabbed.PhysicsBody.MassCenter;
		grabbed.Sleeping = false;

		var delta = hand - center;
		if ( delta.Length < 40 ) nearHold = 0;
		// Wedged behind something: let go instead of grinding it through.
		if ( delta.Length > 90 && nearHold > .6f ) { Release(); return; }
		if ( grabbedHinge )
		{
			// Only a force at that spot: the joint keeps the part along its swing. Setting velocity or turning would fight it.
			var wanted = (delta * 8).ClampLength( HingeSpeed ) + Player.Velocity * .8f;
			var accel = ((wanted - grabbed.GetVelocityAtPoint( center )) * 8).ClampLength( HingeAccel );
			grabbed.ApplyForceAt( center, accel * grabbed.Mass );
			return;
		}
		// Driving velocity with a speed cap can't wind up and explode the way a stiff spring can. mainPlayer's grab handle
		// follows at InterpolationSpeed clamp(1000 / mass, 5, 100), so 10 kg keeps the old snap and 30 kg lags well behind.
		var follow = Math.Clamp( 1000f / grabMass, 5, 100 ) * .12f;
		// The "grab" timeline: the handle's follow speed eases in from nothing over half a second.
		var ramp = MathF.Min( 1, sinceGrab * sinceGrab * 4 );
		var maxSpeed = 700 * Math.Clamp( 40f / grabMass, .3f, 1 );
		grabbed.Velocity = (delta * follow * ramp).ClampLength( maxSpeed ) + Player.Velocity * .8f;
		// Turn it to its held rotation, relative to our heading: world-space axis and angle of the error.
		var error = Rotation.FromYaw( eye.Rotation.Yaw() ) * grabRotation * grabbed.WorldRotation.Inverse;
		var sign = error.w < 0 ? -1 : 1;
		var axis = new Vector3( error.x, error.y, error.z ) * sign;
		var angle = 2 * MathF.Atan2( axis.Length, error.w * sign );
		grabbed.AngularVelocity = (axis.Normal * angle * MathF.Min( 8, follow ) * ramp).ClampLength( 12 );
	}

	/// <summary>
	/// mainPlayer's heavy drag (grabsHeavy): a pull at the grabbed spot that slides the prop along the floor, lifts it no
	/// more than a tilt, and weakens past <see cref="DragFullMass"/> until a fridge or vending machine barely moves.
	/// </summary>
	void Drag( Vector3 hand )
	{
		var point = grabbed.WorldTransform.PointToWorld( grabLocal );
		var pull = hand.WithZ( MathF.Min( hand.z, dragBaseZ + DragLift ) ) - point;
		var flat = pull.WithZ( 0 ).Length;
		if ( flat < 50 ) nearHold = 0;
		if ( flat > 110 && nearHold > .6f ) { Release(); return; }
		Tether( point );
		grabbed.Sleeping = false;
		var strength = Math.Clamp( DragFullMass / grabMass, .05f, 1 ) * (grabMass > TooHeavyMass ? .25f : 1);
		var wanted = (pull * 6).ClampLength( DragSpeed ) + Player.Velocity.WithZ( 0 ) * .8f;
		var accel = ((wanted - grabbed.GetVelocityAtPoint( point )) * 6).ClampLength( DragAccel * strength );
		grabbed.ApplyForceAt( point, accel * grabbed.Mass );
		if ( dragSpin != 0 )
		{
			// Smooth, capped angular turn rate (rad/s) proportional to heavy drag strength instead of raw / Time.Delta spikes.
			var maxYawRad = Math.Clamp( 2.2f * strength, .25f, 2.0f );
			var targetYaw = Math.Clamp( dragSpin.DegreeToRadian() * 4.5f * strength, -maxYawRad, maxYawRad );
			var cur = grabbed.AngularVelocity.z;
			grabbed.AngularVelocity = grabbed.AngularVelocity.WithZ( cur + (targetYaw - cur) * MathF.Min( 1f, Time.Delta * 10f ) );
			dragSpin *= MathF.Max( 0f, 1f - Time.Delta * 14f );
			if ( MathF.Abs( dragSpin ) < .05f ) dragSpin = 0;
		}
		else if ( rotating )
		{
			grabbed.AngularVelocity = grabbed.AngularVelocity.WithZ( grabbed.AngularVelocity.z * MathF.Max( 0f, 1f - Time.Delta * 10f ) );
		}
	}

	/// <summary>
	/// grabsHeavy's leash: walking off drags you back toward the held spot. It tops up the body's velocity, since the
	/// controller rewrites WishVelocity in its own fixed update, in no set order with ours.
	/// </summary>
	void Tether( Vector3 point )
	{
		var toward = (point - Player.WorldPosition).WithZ( 0 );
		var distance = toward.Length;
		if ( distance <= TetherSlack || !Player.IsOnGround ) return;
		var direction = toward / distance;
		var lacking = Math.Clamp( (distance - TetherSlack) / TetherSlack, 0, 2 ) * TetherSpeed - Vector3.Dot( Player.Body.Velocity, direction );
		if ( lacking > 0 ) Player.Body.Velocity += direction * lacking;
	}
}
