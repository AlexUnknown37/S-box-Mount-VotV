using System;
using Sandbox.UI;
using Sandbox.UI.Construct;

namespace Votv;

#if VOTV_TRUSTED
public sealed partial class VotvBunkerHatch : Sandbox.Internal.IUpdateSubscriber { }
public sealed partial class VotvWindTurbine : Sandbox.Internal.IUpdateSubscriber { }
public sealed partial class VotvAlarmLamp : Sandbox.Internal.IUpdateSubscriber { }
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
/// VotV's <c>prop_safe_C</c> combination dial lock: players crack the 3-number combination by listening for the
/// heavier click on each tumbler before the safe's container opens.
/// </summary>
[Title( "VotV Safe Lock" ), Category( "Voices of the Void" ), Icon( "lock" )]
public sealed class VotvSafe : Component, Component.IPressable
{
	public const string ModalKind = "safe";

#pragma warning disable CS0618
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public bool Unlocked { get; set; }
#pragma warning restore CS0618

	readonly int[] _combo = { 3, 7, 2 };
	int _stage, _dial, _entered;

	protected override void OnStart()
	{
		var h = Unreal.VotvCatalog.StableHash( GameObject.Name );
		_combo[0] = (int)(Math.Abs( (long)h ) % 10);
		_combo[1] = Math.Abs( h / 13 ) % 10;
		_combo[2] = Math.Abs( h / 97 ) % 10;
		if ( Networking.IsHost ) VotvInventory.EnsureMeta( GameObject ).ContainerLocked = !Unlocked;
	}

	public Component.IPressable.Tooltip? GetTooltip( Component.IPressable.Event e ) =>
		new( Unlocked ? "Open Safe" : "Crack Safe", Unlocked ? "lock_open" : "lock",
			Unlocked ? "Safe unlocked · E to open" : "Turn dial and listen for the tumbler click" );

	public bool Press( Component.IPressable.Event e )
	{
		if ( e.Source is not PlayerController { IsProxy: false } ) return false;
		var system = Scene.GetAllComponents<VotvPlayerSystem>().FirstOrDefault();
		if ( system is null ) return false;
		if ( Unlocked )
		{
			VotvContainerUi.Open( system, VotvInventory.EnsureMeta( GameObject ) );
			return true;
		}
		_stage = _dial = _entered = 0;
		system.OpenModal( ModalKind, root => BuildUi( system, root ), () => !Unlocked && this.IsValid() );
		return true;
	}

	void BuildUi( VotvPlayerSystem system, Panel root )
	{
		var win = VotvUi.Window( root, "SAFE COMBINATION LOCK", system.CloseModal );
		win.Add.Label( $"Tumbler {_stage + 1} of 3   ·   Current Dial: [ {_dial} ]", "head" );
		win.Add.Label( "Step the dial until you feel/hear a heavier metallic click, then press SET TUMBLER.", "dim" );

		win.Add.Label( _dial == _combo[_stage] ? "★ Heavy tumbler click felt!" : "Light tick...", _dial == _combo[_stage] ? "pause-sec" : "dim" );

		var row = win.Add.Panel( "row" );
		VotvUi.Button( row, "◀ Turn Left", () =>
		{
			_dial = (_dial + 9) % 10;
			VotvAudio.Play( _dial == _combo[_stage] ? "/Game/audio/effects/turnon" : "/Game/audio/effects/tick1", WorldPosition, _dial == _combo[_stage] ? .85f : .4f );
			system.RebuildModal();
		} );
		VotvUi.Button( row, "Turn Right ▶", () =>
		{
			_dial = (_dial + 1) % 10;
			VotvAudio.Play( _dial == _combo[_stage] ? "/Game/audio/effects/turnon" : "/Game/audio/effects/tick1", WorldPosition, _dial == _combo[_stage] ? .85f : .4f );
			system.RebuildModal();
		} );
		VotvUi.Button( row, "SET TUMBLER", () =>
		{
			if ( _dial == _combo[_stage] )
			{
				_entered = _entered * 10 + _dial;
				_stage++;
				VotvAudio.PlayNetworked( "/Game/audio/effects/button_keypad_success", WorldPosition, .75f );
				if ( _stage >= 3 )
				{
					RequestUnlock( _entered );
					_stage = _entered = 0;
					system.CloseModal();
					return;
				}
			}
			else
			{
				_stage = _entered = 0;
				VotvAudio.PlayNetworked( "deny", WorldPosition, .6f );
				system.Toast( "Wrong tumbler — lock reset!" );
			}
			system.RebuildModal();
		} );
	}

	[Rpc.Host]
	public void RequestUnlock( int combination )
	{
#if VOTV_TRUSTED
		var method = Game.TypeLibrary.GetType<VotvSafe>()?.GetMethod( nameof( RequestUnlock ) );
		if ( method == null ) { if ( Networking.IsHost ) HostUnlock( combination ); return; }
		var wrapped = new WrappedMethod
		{
			Object = this, MethodIdentity = method.Identity, MethodName = nameof( RequestUnlock ), TypeName = typeof( VotvSafe ).FullName,
			Attributes = new Attribute[] { new Rpc.HostAttribute() }, Resume = () => HostUnlock( combination )
		};
		__rpc_Wrapper( in wrapped, combination );
#else
		HostUnlock( combination );
#endif
	}

	void HostUnlock( int combination )
	{
		if ( !Networking.IsHost || Unlocked || !VotvRpcGuard.CallerNear( Scene, WorldPosition, 240 )
			|| combination != _combo[0] * 100 + _combo[1] * 10 + _combo[2] ) return;
		Unlocked = true;
		if ( GetComponent<VotvPropMeta>() is { } meta ) meta.ContainerLocked = false;
	}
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
		target.LocalRotation *= Rotation.FromRoll( rpm * Time.Delta );
	}
}

/// <summary>VotV's <c>prop_garbageContainer_C</c> & <c>prop_garbageBin_*</c>: dispose trash for cleanliness credits.</summary>
[Title( "VotV Dumpster / Bin" ), Category( "Voices of the Void" ), Icon( "delete" )]
public sealed class VotvDumpster : Component, Component.IPressable
{
	public Component.IPressable.Tooltip? GetTooltip( Component.IPressable.Event e ) =>
		new( "Trash Bin / Dumpster", "delete", "Press E while holding trash/bags to dispose (+pts)" );

	public bool Press( Component.IPressable.Event e )
	{
		if ( e.Source is not PlayerController { IsProxy: false } ) return false;
		var system = Scene.GetAllComponents<VotvPlayerSystem>().FirstOrDefault();
		if ( system is null || !system.IsVotvMode ) return false;

		var held = system.Inventory.Equipped;
		if ( Networking.IsHost && held != null && IsTrash( held ) && VotvRpcGuard.CallerNear( Scene, WorldPosition, 240 )
			&& held.Stashed?.GetComponent<VotvPropMeta>( true ) is not { ValidForRedemption: false } )
		{
			var pay = $"{held.PropId} {held.DisplayName}".Contains( "bag", StringComparison.OrdinalIgnoreCase ) ? 2 : 1;
			system.Inventory.ConsumeEquipped();
			VotvReceiver.Of( Scene )?.AddPoints( pay );
			VotvAudio.PlayNetworked( "/Game/audio/effects/garbage_use", WorldPosition, .75f );
			system.Toast( $"Disposed {held.DisplayName} (+{pay} pts)" );
			return true;
		}
		RequestDispose();
		return true;
	}

	[Rpc.Host]
	public void RequestDispose()
	{
#if VOTV_TRUSTED
		var method = Game.TypeLibrary.GetType<VotvDumpster>()?.GetMethod( nameof( RequestDispose ) );
		if ( method != null )
		{
			var wrapped = new WrappedMethod
			{
				Object = this, MethodIdentity = method.Identity, MethodName = nameof( RequestDispose ), TypeName = typeof( VotvDumpster ).FullName,
				Attributes = new Attribute[] { new Rpc.HostAttribute() }, Resume = HostDispose
			};
			__rpc_Wrapper( in wrapped );
			return;
		}
#endif
		HostDispose();
	}

	void HostDispose()
	{
		if ( !Networking.IsHost || !VotvRpcGuard.CallerNear( Scene, WorldPosition, 240 ) ) return;
		var sync = VotvWorldSync.Find( Scene );
		var box = BBox.FromPositionAndSize( WorldPosition + Vector3.Up * 24f, new Vector3( 72f, 72f, 56f ) );
		var bags = Scene.FindInPhysics( box )
			.Select( go => go.Components.Get<VotvPropMeta>( FindMode.EverythingInSelfAndAncestors ) )
			.Where( m => m.IsValid() && m.ValidForRedemption && m.GameObject.Active && m.GameObject != GameObject && IsTrash( m ) )
			.Distinct().ToList();
		if ( bags.Count > 0 )
		{
			var total = 0;
			foreach ( var b in bags )
			{
				total += (b.PropId ?? "").Contains( "bag", StringComparison.OrdinalIgnoreCase ) ? 2 : 1;
				if ( sync.IsValid() ) sync.ConsumeWorldProp( b );
				else b.GameObject.Enabled = false;
			}
			VotvReceiver.Of( Scene )?.AddPoints( total );
			VotvAudio.PlayNetworked( "/Game/audio/effects/garbage_use", WorldPosition, .75f );
			sync?.Tell( VotvRpcGuard.Caller( Scene ), $"Cleared {bags.Count} trash item(s) (+{total} pts)" );
			return;
		}
		sync?.Tell( VotvRpcGuard.Caller( Scene ), "Drop trash in the dumpster, then press E." );
	}

	static bool IsTrash( VotvItem i ) => i.Kind == VotvItemKind.GarbagePile
		|| $"{i.PropId} {i.ActorClass} {i.DisplayName}".ToLowerInvariant() is var s
		&& (s.Contains( "garbbag" ) || s.Contains( "garbage" ) || s.Contains( "trash" ) || VotvSurvival.IsEmpty( i.PropId, i.ActorClass ));

	static bool IsTrash( VotvPropMeta m ) => m.Kind == VotvItemKind.GarbagePile
		|| $"{m.PropId} {m.ActorClass} {m.DisplayName}".ToLowerInvariant() is var s
		&& (s.Contains( "garbbag" ) || s.Contains( "garbage" ) || s.Contains( "trash" ) || VotvSurvival.IsEmpty( m.PropId, m.ActorClass ));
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
