using System;
using Sandbox.UI;
using Sandbox.UI.Construct;
using Votv.Unreal;

namespace Votv;

#if VOTV_TRUSTED
public sealed partial class VotvBunkerHatch : Sandbox.Internal.IUpdateSubscriber { }
public sealed partial class VotvWindTurbine : Sandbox.Internal.IUpdateSubscriber { }
public sealed partial class VotvAlarmLamp : Sandbox.Internal.IUpdateSubscriber { }
public sealed partial class VotvGarbageBin : Sandbox.Internal.IFixedUpdateSubscriber { }
public sealed partial class VotvSafe : Sandbox.Internal.IUpdateSubscriber { }
#endif

/// <summary>VotV's <c>atm_C</c>: withdraw physical cash (<c>physmoney</c>) or check/deposit shared points.</summary>
[Title( "VotV ATM" ), Category( "Voices of the Void" ), Icon( "atm" )]
public sealed class VotvAtm : Component, Component.IPressable
{
	public const string ModalKind = "atm";

	public Component.IPressable.Tooltip? GetTooltip( Component.IPressable.Event e ) =>
		new( "ATM", "atm", "Withdraw cash or check balance" );

	public bool Press( Component.IPressable.Event e )
	{
		if ( e.Source is not PlayerController { IsProxy: false } ) return false;
		var system = Scene.GetAllComponents<VotvPlayerSystem>().FirstOrDefault();
		if ( system is null || !system.IsVotvMode ) { VotvShared.ShowToast( "Enter VotV mode (P) to use the ATM." ); return true; }
		system.OpenModal( ModalKind, root => BuildUi( system, root ) );
		return true;
	}

	void BuildUi( VotvPlayerSystem system, Panel root )
	{
		var recv = VotvReceiver.Of( Scene );
		var points = recv.IsValid() ? recv.Desk.Credits : 0;
		var win = VotvUi.Window( root, "STOLAS ATM", system.CloseModal );
		win.Add.Label( $"Account Balance: {points} pts", "head" );
		win.Add.Label( "Withdraw physical cash bundles or deposit cash from your pockets.", "dim" );

		var wRow = win.Add.Panel( "row" );
		VotvUi.Button( wRow, "Withdraw 25 pts", () => { RequestWithdraw( 25 ); system.CloseModal(); }, points >= 25 );
		VotvUi.Button( wRow, "Withdraw 100 pts", () => { RequestWithdraw( 100 ); system.CloseModal(); }, points >= 100 );

		var cashItems = system.Inventory.Carried.Where( i => CashValue( i.PropId, i.ActorClass ) > 0 ).ToList();
		if ( Networking.IsHost && cashItems.Count > 0 )
		{
			var dRow = win.Add.Panel( "row" );
			VotvUi.Button( dRow, $"Deposit {cashItems.Count} cash item(s) in pockets", () =>
			{
				if ( !recv.IsValid() || !VotvRpcGuard.CallerNear( Scene, WorldPosition, 240 ) ) return;
				var total = 0;
				foreach ( var ci in cashItems )
				{
					if ( !system.Inventory.Has( ci ) || ci.Stashed?.GetComponent<VotvPropMeta>( true ) is { ValidForRedemption: false } ) continue;
					total += CashValue( ci.PropId, ci.ActorClass );
					system.Inventory.Consume( ci );
				}
				if ( total > 0 ) recv.AddPoints( total );
				VotvAudio.PlayNetworked( "/Game/audio/effects/button_keypad_success", WorldPosition, .7f );
				system.Toast( $"Deposited +{total} pts!" );
				system.CloseModal();
			} );
		}
		var depositRow = win.Add.Panel( "row" );
		VotvUi.Button( depositRow, "Deposit cash placed beside ATM", () => { RequestWithdraw( 0 ); system.CloseModal(); } );
	}

	internal static int CashValue( string propId, string actorClass )
	{
		var id = (propId ?? "").ToLowerInvariant();
		if ( id.StartsWith( "pmoney_b_" ) || id.StartsWith( "pmoney_c_" ) )
			return int.TryParse( id.AsSpan( "pmoney_b_".Length ), out var value ) && value is 1 or 2 or 5 or 10 or 16 or 20 or 50 or 100 or 200 or 1000 ? value : 0;
		var sack = id.StartsWith( "pasck", StringComparison.Ordinal ) ? id : (actorClass ?? "").ToLowerInvariant();
		if ( !sack.StartsWith( "pasck", StringComparison.Ordinal ) && !sack.StartsWith( "prop_pointsack", StringComparison.Ordinal ) ) return 0;
		return sack.Contains( "_l", StringComparison.Ordinal ) ? 200 : sack.Contains( "_m", StringComparison.Ordinal ) ? 100
			: sack.Contains( "_s", StringComparison.Ordinal ) ? 50 : 25;
	}

	[Rpc.Host]
	public void RequestWithdraw( int amount )
	{
#if VOTV_TRUSTED
		var method = Game.TypeLibrary.GetType<VotvAtm>()?.GetMethod( nameof( RequestWithdraw ) );
		if ( method == null ) { if ( Networking.IsHost ) HostWithdraw( amount ); return; }
		var wrapped = new WrappedMethod
		{
			Object = this, MethodIdentity = method.Identity, MethodName = nameof( RequestWithdraw ), TypeName = typeof( VotvAtm ).FullName,
			Attributes = new Attribute[] { new Rpc.HostAttribute() }, Resume = () => HostWithdraw( amount )
		};
		__rpc_Wrapper( in wrapped, amount );
#else
		HostWithdraw( amount );
#endif
	}

	void HostWithdraw( int amount )
	{
		if ( !Networking.IsHost || amount is not (0 or 25 or 100) || !VotvRpcGuard.CallerNear( Scene, WorldPosition, 240 ) ) return;
		var recv = VotvReceiver.Of( Scene );
		if ( !recv.IsValid() ) return;
		if ( amount == 0 )
		{
			var sync = VotvWorldSync.Find( Scene );
			if ( !sync.IsValid() ) return;
			var total = 0;
			foreach ( var cash in Scene.GetAllComponents<VotvPropMeta>() )
			{
				if ( !cash.IsValid() || !cash.ValidForRedemption || !cash.GameObject.Active || cash.WorldPosition.Distance( WorldPosition ) > 64f ) continue;
				var value = CashValue( cash.PropId, cash.ActorClass );
				if ( value <= 0 ) continue;
				total += value;
				sync.ConsumeWorldProp( cash );
			}
			recv.AddPoints( total );
			sync.Tell( VotvRpcGuard.Caller( Scene ), total > 0 ? $"Deposited +{total} pts." : "Drop cash beside the ATM first." );
			return;
		}
		var bills = amount == 100 ? new[] { "pmoney_b_100" } : new[] { "pmoney_b_20", "pmoney_c_5" };
		if ( VotvPropCatalog.Catalog is not { } catalog || bills.Any( id => !catalog.Props.ContainsKey( id ) ) || !recv.TrySpendPoints( amount ) )
		{
			VotvAudio.PlayNetworked( "deny", WorldPosition, .6f );
			return;
		}
		var pos = WorldPosition + WorldRotation.Forward * 24f + Vector3.Up * 12f;
		var spawned = new List<GameObject>( bills.Length );
		foreach ( var bill in bills )
		{
			var go = VotvPropCatalog.Spawn( bill, pos + Vector3.Up * spawned.Count * 2f, WorldRotation, WorldRotation.Forward * 30f );
			if ( go.IsValid() ) { spawned.Add( go ); continue; }
			foreach ( var partial in spawned ) partial.Destroy();
			recv.AddPoints( amount );
			return;
		}
		VotvAudio.PlayNetworked( "/Game/audio/effects/button_keypad_success", WorldPosition, .7f );
	}
}

/// <summary>
/// VotV's <c>prop_safe_C</c> and its child <c>prop_safeDoor_C</c> (docs/safe.md). Use on the locked door
/// (<see cref="VotvHingeProp.Safe"/>) opens ui_safe; each wheel notch (or arrow key) turns the dial one number, and turning
/// back the other way enters the number shown. The right eight digits unlock the door and spawn @objects in the spawnbox.
/// The host keeps the password and the dial (<see cref="SafeDial"/>) and tells only the turning player what VotV lets them hear.
/// </summary>
[Title( "VotV Safe" ), Category( "Voices of the Void" ), Icon( "lock" )]
public sealed partial class VotvSafe : Component
{
	public const string ModalKind = "safe";
	const string Widget = "/Game/umg/interfaces/ui_safe";
	const string Tick = "/Game/audio/effects/tick1";

#pragma warning disable CS0618
	/// <summary>prop_safe @locked; the door reads it (updLock copies it to the door's @locked).</summary>
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public bool Locked { get; set; } = true;
#pragma warning restore CS0618

	/// <summary>Host: prop_safe @password, never synced; empty rolls <see cref="SafeDial.NewPassword"/> (ReceiveBeginPlay).</summary>
	public string Password { get; set; }
	/// <summary>prop_safe @objects: the list_props rows opened() spawns.</summary>
	public List<string> Objects { get; set; } = new();

	/// <summary>The prop_safeDoor_C hung on it by the map, or null.</summary>
	public VotvHingeProp Door => Scene.GetAllComponents<VotvHingeProp>().FirstOrDefault( h => h.Safe == this );

	/// <summary>Host: the door's @number, @dir and @pass.</summary>
	readonly SafeDial _dial = new();
	VotvPlayerSystem _system;
	UmgPanel _ui;
	/// <summary>Since openAnim() started on this screen.</summary>
	TimeSince? _opening;

	bool Dialing => _ui is { IsValid: true } && _system.IsValid() && _system.ModalKind == ModalKind;

	protected override void OnStart()
	{
		if ( Networking.IsHost && string.IsNullOrEmpty( Password ) ) Password = SafeDial.NewPassword();
	}

	/// <summary>actionOptionIndex(4) → ui_safe.enter(safe): opens the dial here, resets it on the host.</summary>
	internal bool Enter()
	{
		_system = Scene.GetAllComponents<VotvPlayerSystem>().FirstOrDefault();
		if ( _system is null ) return false;
		_opening = null;
		// The widget as built is enter()'s setScrollAngle() at number 0 and reset(): every text_num "0", img_numberPos at 0.
		_system.OpenModal( ModalKind, root =>
		{
			_ui = UmgPanel.Load( Widget );
			if ( _ui is not null ) root.AddChild( _ui );
		}, () => this.IsValid() );
		_system.Toast( "Use Mouse Wheel or Right and Left arrows" );
		RequestEnter();
		return true;
	}

	protected override void OnUpdate()
	{
		if ( !Dialing ) return;
		if ( _opening is { } since )
		{
			// openAnimationTL__UpdateFunc (@1381-@1513): both handles to Lerp(0, 360, a); __FinishedFunc (@1641): ui_safe.quit()
			var angle = 360 * SafeDial.OpenAnim( since );
			_ui.SetTransform( "canvas_handle", angleDeg: angle );
			_ui.SetTransform( "canvas_handle_shadow", angleDeg: angle );
			if ( since >= SafeDial.OpenAnimLength ) { _system.CloseModal(); return; }
		}
		// ui_safe.OnMouseWheel: delta > 0 scrollUp, < 0 scrollDown; OnKeyDown Right / Left: scrollUp / scrollDown.
		// OnKeyUp Escape / Tab quit() is VotvPlayerSystem.UpdateModal's.
		var wheel = Input.MouseWheel.y;
		Input.MouseWheel = default;
		for ( var i = 0; i < (int)MathF.Ceiling( MathF.Abs( wheel ) ); i++ ) RequestScroll( wheel > 0, true );
		if ( Input.Keyboard.Pressed( "rightarrow" ) ) RequestScroll( true, false );
		if ( Input.Keyboard.Pressed( "leftarrow" ) ) RequestScroll( false, false );
	}

	[Rpc.Host]
	public void RequestEnter()
	{
#if VOTV_TRUSTED
		if ( Relay( nameof( RequestEnter ), new Rpc.HostAttribute(), HostEnter ) ) return;
#endif
		HostEnter();
	}

	void HostEnter()
	{
		// actionOptionIndex @234: only while the safe is locked
		if ( !Networking.IsHost || !Locked || !VotvRpcGuard.CallerNear( Scene, WorldPosition, 250 ) ) return;
		_dial.Enter();
	}

	[Rpc.Host]
	public void RequestScroll( bool up, bool wheel )
	{
#if VOTV_TRUSTED
		if ( Relay( nameof( RequestScroll ), new Rpc.HostAttribute(), () => HostScroll( up, wheel ), up, wheel ) ) return;
#endif
		HostScroll( up, wheel );
	}

	void HostScroll( bool up, bool wheel )
	{
		if ( !Networking.IsHost || !VotvRpcGuard.CallerNear( Scene, WorldPosition, 250 ) ) return;
		if ( string.IsNullOrEmpty( Password ) ) Password = SafeDial.NewPassword();
		// The dial turns while locked, and through openAnim after the right code (ui_safe stays up, @pass already full).
		if ( !Locked && _dial.Pass.Length < Password.Length ) return;
		var step = _dial.Scroll( up, Password );
		if ( step.HasFlag( SafeDial.Step.Opened ) ) Unlock();
		// Only what VotV lets the turning player hear and see: the ticks, the digit count, reset or open.
		var connection = VotvRpcGuard.Caller( Scene )?.Network.Owner;
		if ( connection == null || connection == Connection.Local ) ShowTurn( _dial.Number, _dial.Pass.Length, (int)step, wheel );
		else using ( Rpc.FilterInclude( connection ) ) Turned( _dial.Number, _dial.Pass.Length, (int)step, wheel );
	}

	[Rpc.Broadcast( NetFlags.HostOnly | NetFlags.Reliable )]
	public void Turned( int number, int length, int step, bool wheel )
	{
#if VOTV_TRUSTED
		if ( Relay( nameof( Turned ), new Rpc.BroadcastAttribute( NetFlags.HostOnly | NetFlags.Reliable ), () => ShowTurn( number, length, step, wheel ),
			number, length, step, wheel ) ) return;
#endif
		ShowTurn( number, length, step, wheel );
	}

	/// <summary>The turning player's side of scrollUp / scrollDown, in VotV's order (all PlaySound2D).</summary>
	void ShowTurn( int number, int length, int step, bool wheel )
	{
		if ( !Dialing ) return;
		var s = (SafeDial.Step)step;
		Play2D( Tick, .4f, 2 ); // tick_next
		if ( s.HasFlag( SafeDial.Step.Committed ) )
		{
			if ( s.HasFlag( SafeDial.Step.Opened ) || s.HasFlag( SafeDial.Step.Reset ) )
				for ( var i = 0; i < 8; i++ ) _ui.SetText( $"text_num_{i}", "0" ); // checkPass: ui_safe.reset()
			if ( s.HasFlag( SafeDial.Step.Opened ) )
			{
				Play2D( "/Game/audio/sort/mechanicalssmaller4", .5f, 1.5f );
				_opening = 0; // openAnim(): openAnimationTL.PlayFromStart
				// soundOpen's key at 0: PlaySound2D(rozdoor, 1, 0); UE clamps pitch to its 0.4 minimum
				Play2D( "/Game/audio/effects/rozdoor", 1, .4f );
			}
			if ( s.HasFlag( SafeDial.Step.Reset ) ) Play2D( "/Game/audio/sort/mechanicalssmaller2", .5f, 1.5f );
			Play2D( "/Game/audio/sort/mechanicalssmaller1", .3f, 2 );
			_ui.SetCanvasOffset( "img_numberPos", length * 50, 0 ); // setPos
		}
		if ( s.HasFlag( SafeDial.Step.Correct ) ) Play2D( Tick, .6f, 1.7f ); // tick_correct
		// addNum: setNumber(len(pass), number) sets text_num_0..7 (none past 7)
		if ( length < 8 ) _ui.SetText( $"text_num_{length}", number.ToString() );
		if ( !wheel ) return;
		// setScrollAngle (after the wheel only, not the arrow keys)
		_ui.SetTransform( "canvas_scroll", angleDeg: number / 10f * 360 );
		_ui.SetTransform( "canvas_scroll_shadow", angleDeg: number / 10f * 360 );
	}

	void Play2D( string sound, float volume, float pitch )
	{
		if ( VotvAudio.Play( sound, WorldPosition, volume, pitch ) is not { } handle ) return;
		handle.SpacialBlend = 0;
		handle.DistanceAttenuation = false;
		handle.OcclusionEnabled = false;
	}

	/// <summary>checkPass @342-@411 and hacked @14-@39: locked = false, updLock() (the door reads <see cref="Locked"/>), opened().</summary>
	void Unlock()
	{
		Locked = false;
		// opened(): each @objects row at a random point of spawnbox ((0, 0, 58) ± (20, 16, 30) in actor space), actor rotation, scale 1
		foreach ( var row in Objects ?? new() )
		{
			var local = new Vector3( Game.Random.Float( -20, 20 ), Game.Random.Float( -16, 16 ), 58 + Game.Random.Float( -30, 30 ) );
			VotvPropCatalog.Spawn( row, WorldTransform.PointToWorld( local * UnrealSpace.Scale ), WorldRotation, Vector3.Zero );
		}
	}

	/// <summary>
	/// Host: prop_safe.broken and prop_safeDoor.broken (both hacked()): if locked, unlock and opened(), without sound or openAnim.
	/// VotV's callers are the hacksaw finishing a cut and comp_physicsImpact breaking a list_breakableProps prop; the port has neither for safes.
	/// </summary>
	internal void Hacked()
	{
		if ( Networking.IsHost && Locked ) Unlock();
	}

#if VOTV_TRUSTED
	bool Relay( string method, Attribute attribute, Action resume, params object[] args )
	{
		if ( Game.TypeLibrary.GetType<VotvSafe>()?.GetMethod( method ) is not { } description ) return false;
		var wrapped = new WrappedMethod
		{
			Object = this, MethodIdentity = description.Identity, MethodName = method, TypeName = typeof( VotvSafe ).FullName,
			Attributes = new[] { attribute }, Resume = resume
		};
		__rpc_Wrapper( in wrapped, args );
		return true;
	}
#endif
}

/// <summary>VotV's <c>bunkerHatch_C</c>: pry open with a crowbar or unlock with a keycard, then swing open/shut.</summary>
[Title( "VotV Bunker Hatch" ), Category( "Voices of the Void" ), Icon( "door_sliding" )]
public sealed partial class VotvBunkerHatch : Component, Component.IPressable
{
#pragma warning disable CS0618
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public bool Unlocked { get; set; }
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public bool Open { get; set; }
#pragma warning restore CS0618

	Rotation _closedRot;
	float _alpha;

	protected override void OnStart() => _closedRot = LocalRotation;

	public Component.IPressable.Tooltip? GetTooltip( Component.IPressable.Event e ) =>
		new( !Unlocked ? "Locked Bunker Hatch" : Open ? "Close Bunker Hatch" : "Open Bunker Hatch",
			"meeting_room", !Unlocked ? "Use with Keycard or Crowbar to unseal" : "E to toggle hatch" );

	public bool Press( Component.IPressable.Event e )
	{
		if ( e.Source is not PlayerController { IsProxy: false } ) return false;
		RequestToggle( !Unlocked );
		return true;
	}

	[Rpc.Host]
	public void RequestToggle( bool unlock )
	{
#if VOTV_TRUSTED
		var method = Game.TypeLibrary.GetType<VotvBunkerHatch>()?.GetMethod( nameof( RequestToggle ) );
		if ( method == null ) { if ( Networking.IsHost ) HostToggle( unlock ); return; }
		var wrapped = new WrappedMethod
		{
			Object = this, MethodIdentity = method.Identity, MethodName = nameof( RequestToggle ), TypeName = typeof( VotvBunkerHatch ).FullName,
			Attributes = new Attribute[] { new Rpc.HostAttribute() }, Resume = () => HostToggle( unlock )
		};
		__rpc_Wrapper( in wrapped, unlock );
#else
		HostToggle( unlock );
#endif
	}

	void HostToggle( bool unlock )
	{
		if ( !Networking.IsHost || !VotvRpcGuard.CallerNear( Scene, WorldPosition, 260 ) ) return;
		if ( !Unlocked && unlock )
		{
			var caller = VotvRpcGuard.Caller( Scene );
			var held = caller is { IsProxy: false }
				? Scene.GetAllComponents<VotvPlayerSystem>().FirstOrDefault()?.Inventory.Equipped : null;
			var heldTool = held != null && IsTool( held.Kind )
				&& held.Stashed?.GetComponent<VotvPropMeta>( true ) is not { ValidForRedemption: false };
			Unlocked = heldTool || Scene.GetAllComponents<VotvPropMeta>().Any( m => m.IsValid() && m.ValidForRedemption && m.GameObject.Active
				&& IsTool( m.Kind ) && m.WorldPosition.Distance( WorldPosition ) <= 64f );
		}
		if ( !Unlocked )
		{
			VotvWorldSync.Find( Scene )?.Tell( VotvRpcGuard.Caller( Scene ), "Bunker hatch is sealed. Place a keycard or crowbar beside it." );
			return;
		}
		Open = !Open;
		VotvAudio.PlayNetworked( Open ? "door_open" : "door_close", WorldPosition, .85f );
	}

	static bool IsTool( VotvItemKind kind ) => kind is VotvItemKind.Keycard or VotvItemKind.Crowbar;

	protected override void OnUpdate()
	{
		var target = Open ? 1f : 0f;
		if ( MathF.Abs( _alpha - target ) < 1e-3f ) return;
		_alpha = _alpha.Approach( target, Time.Delta * 1.6f );
		LocalRotation = _closedRot * Rotation.FromPitch( -88f * _alpha );
	}
}

/// <summary>VotV's <c>telescope_C</c>: stargazing eyepiece UI showing sky coordinates and current celestial objects.</summary>
[Title( "VotV Telescope" ), Category( "Voices of the Void" ), Icon( "visibility" )]
public sealed class VotvTelescope : Component, Component.IPressable
{
	public const string ModalKind = "telescope";

	public Component.IPressable.Tooltip? GetTooltip( Component.IPressable.Event e ) =>
		new( "Telescope", "visibility", "Look through eyepiece at the sky" );

	public bool Press( Component.IPressable.Event e )
	{
		if ( e.Source is not PlayerController { IsProxy: false } ) return false;
		var system = Scene.GetAllComponents<VotvPlayerSystem>().FirstOrDefault();
		if ( system is null ) return false;
		system.OpenModal( ModalKind, root => BuildUi( system, root ) );
		return true;
	}

	void BuildUi( VotvPlayerSystem system, Panel root )
	{
		var clk = VotvDayNight.Find( Scene );
		var recv = VotvReceiver.Of( Scene );
		var night = clk.IsValid() && (clk.TimeOfDay < .23f || clk.TimeOfDay > .78f);
		var win = VotvUi.Window( root, "OBSERVATORY TELESCOPE", system.CloseModal );
		win.Add.Label( $"Sky Time: {(clk.IsValid() ? clk.Tracker : "--:--")}   ·   Visibility: {(night ? "CLEAR NIGHT SKY" : "DAYLIGHT GLARE")}", "dim" );

		var list = win.Add.Panel( "list" );
		if ( !night )
		{
			list.Add.Label( "The sun is too bright to resolve deep-space objects cleanly. Return after dusk (19:00–05:30).", "dim" );
		}
		else
		{
			var ret = recv.IsValid() ? recv.Desk.Returns : null;
			var count = ret != null ? ret.Length / 3 : 0;
			if ( count == 0 )
				list.Add.Label( "No active radio anomalies spotted in the current sector.", "dim" );
			else
			{
				list.Add.Label( $"Detected {count} celestial radio source(s) in current sky sector:", "pause-sec" );
				for ( var i = 0; i < count; i++ )
				{
					var row = list.Add.Panel( "row" );
					row.Add.Label( $"SOURCE #{i + 1:00}   AZ {ret[i * 3]:0.0}   ALT {ret[i * 3 + 1]:0.0}", "name" );
					row.Add.Label( $"Strength {ret[i * 3 + 2]:0.0}", "dim" );
				}
			}
		}
	}
}

/// <summary>VotV's <c>windturbine_C</c>: smoothly spins its rotor with <see cref="VotvWeather.WindIntensity"/>.</summary>
[Title( "VotV Wind Turbine" ), Category( "Voices of the Void" ), Icon( "air" )]
public sealed partial class VotvWindTurbine : Component
{
	[Property] public GameObject Rotor { get; set; }

	protected override void OnUpdate()
	{
		var target = Rotor.IsValid() ? Rotor : GameObject;
		var wind = VotvWeather.Find( Scene )?.WindIntensity ?? 0.35f;
		var rpm = 18f + Math.Clamp( wind, 0f, 5f ) * 48f;
		// windturbine_C "Set Rots" @25: axis_blades gets MakeRotator(Roll 0, Pitch alpha_blades, Yaw 0); the shaft runs along Y.
		target.LocalRotation *= Rotation.FromPitch( rpm * Time.Delta );
	}
}

/// <summary>
/// VotV's <c>prop_garbageBin_C</c>, a <c>prop_container_C</c> (docs/containers.md): a loose prop that lands in the bin's
/// mouth goes into its storage, as prop_container.putObjectIn_overlap does. Opening, taking out and saving are the shared
/// container code's (<see cref="VotvStorage"/>, <see cref="VotvWorldSync.RestoreContainer"/>). The host decides.
/// </summary>
[Title( "VotV Garbage Bin" ), Category( "Voices of the Void" ), Icon( "delete" )]
public sealed partial class VotvGarbageBin : Component
{
	// prop_garbageBin overlap_GEN_VARIABLE: BoxExtent (22,22,5) at (0,0,84) Unreal cm, QueryOnly (prop_container's own is NoCollision).
	static readonly Vector3 MouthCentre = new( 0, 0, 84 ), MouthExtent = new( 22, 22, 5 );
	TimeUntil _check;

	protected override void OnFixedUpdate()
	{
		if ( !Networking.IsHost || !_check ) return;
		_check = 0.1f; // prop_container @overlapDelay
		if ( GetComponent<VotvPropMeta>() is not { Kind: VotvItemKind.Container, ContainerLocked: false } meta
			|| VotvWorldSync.Find( Scene ) is not { } sync ) return;
		// shortcut: the box's world AABB, so a tipped bin's mouth reaches a little wider; test the rotated box if that bites.
		var mouth = BBox.FromPositionAndSize( MouthCentre * UnrealSpace.Scale, MouthExtent * 2 * UnrealSpace.Scale ).Transform( WorldTransform );
		// putObjectIn_overlap: a simulating prop the player could pick up (canPickup: canHold, not static or frozen); addObject
		// also wants canCollect and not heavy: VotvInventory.CanHold and CanCollect. MotionEnabled leaves settled mounds out.
		var tossed = Scene.FindInPhysics( mouth )
			.Select( g => g.Components.Get<Rigidbody>( FindMode.EnabledInSelf | FindMode.InAncestors ) )
			.Where( b => b.IsValid() && b.MotionEnabled && b.GameObject != GameObject && VotvInventory.CanHold( b.GameObject ) && VotvInventory.CanCollect( b.GameObject ) )
			.Select( b => b.GameObject ).Distinct().ToList();
		if ( tossed.Count == 0 ) return;
		var storage = VotvStorage.Of( meta );
		var stored = false;
		foreach ( var go in tossed )
		{
			var item = VotvInventory.Describe( go );
			// propInventory.addObject: only while the bin's volume has room; otherwise it stays where it fell.
			if ( !VotvItem.Fits( storage.Items, item, storage.Capacity ) ) continue;
			if ( go.Network.Active && go.IsProxy ) go.Network.DropOwnership();
			sync.SetHidden( go.Id, true );
			storage.Items.Add( item );
			stored = true;
		}
		if ( !stored ) return;
		sync.RestoreContainer( GameObject.Id, meta, storage.Items );
		VotvAudio.PlayNetworked( "/Game/audio/effects/inventory_Cue", WorldPosition ); // prop_container Audio component's sound
	}
}

/// <summary>VotV's <c>alarmLamp_C</c>: blinks & spins red during active base alerts / major events.</summary>
[Title( "VotV Alarm Lamp" ), Category( "Voices of the Void" ), Icon( "emergency" )]
public sealed partial class VotvAlarmLamp : Component
{
	PointLight _light;

	protected override void OnUpdate()
	{
		var dir = VotvEventDirector.Find( Scene );
		var alert = dir.IsValid() && !string.IsNullOrEmpty( dir.ActiveEvent ) && dir.ActiveEvent != "spooky";
		if ( !alert )
		{
			if ( _light.IsValid() ) _light.Enabled = false;
			return;
		}
		if ( !_light.IsValid() )
		{
			var go = new GameObject( GameObject, true, "Alarm glow" ) { NetworkMode = NetworkMode.Never, LocalPosition = Vector3.Down * 6f };
			_light = go.AddComponent<PointLight>();
			(_light.LightColor, _light.Radius, _light.Attenuation, _light.Shadows) = (new Color( 1f, .06f, .04f ) * 2.2f, 180f, 10000f / (36f * 36f), false);
		}
		_light.Enabled = (Time.Now * 2.2f) % 1f < .5f;
	}
}
