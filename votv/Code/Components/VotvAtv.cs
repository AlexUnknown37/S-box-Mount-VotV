using System;
using System.Collections.Generic;
using Sandbox.UI;
using Sandbox.UI.Construct;

namespace Votv;

#if VOTV_TRUSTED
public sealed partial class VotvAtv : Sandbox.Internal.IFixedUpdateSubscriber, Sandbox.Internal.IUpdateSubscriber { }
#endif

/// <summary>
/// VotV's ATV_C (docs/atv.md): a raycast-wheel port of its feel (torqAlpha ramp, front-wheel governor, speed-sensitive
/// steering, rear-axle handbrake, speed-scaled downforce and angular damping) plus fuel, battery, health, headlights,
/// horn, zoom and the physical upgrades (enum_physicalModules 8–19, 33). The host owns every resource value; the rider
/// sends its held keys (<see cref="RequestControls"/>) and toggles, and simulates the body itself while seated.
/// </summary>
[Title( "VotV ATV" )]
public sealed partial class VotvAtv : Component, IVotvActivatable, ICameraModifier
{
	Rigidbody _body;
	BaseChair _seat;
	float wheelSpin;
	Vector3 previousPosition;
	(GameObject Part, Rotation Bind, bool Wheel, bool Steers)[] visualParts;
#pragma warning disable CS0618 // Standalone mount DLL has no generated sync setter.
	/// <summary>Front-wheel yaw (0.5 × the handlebar angle A, §3.3), for proxies' wheels and handlebar.</summary>
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public float Steering { get; set; }
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public float Fuel { get; set; } = 100;
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public float Battery { get; set; } = 100;
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public float Health { get; set; } = 100;
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public bool LightsOn { get; set; }
	/// <summary>The handbrake (atv_brake toggle, §4.5); on by default so a parked ATV holds.</summary>
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public bool Brake { get; set; } = true;
	/// <summary>isDrive: throttle held, handbrake off and the engine able to run (§4.4).</summary>
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public bool Driving { get; set; }
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public bool Turbo { get; set; }
	/// <summary>Bit n set = enum_physicalModules n fitted (§11).</summary>
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public long InstalledUpgrades { get; set; }
#pragma warning restore CS0618
	PlayerController _lastRider;
	/// <summary>Raised on the rider's own machine after they're thrown off: (rider, launch velocity, reason).</summary>
	public static Action<PlayerController, Vector3, string> OnRiderEjected;
	PlayerController _tracked;
	Vector3 _lastVelocity;
	float _overturned;
	TimeUntil _ejectReady;
	/// <summary>Host: the rider was handed ownership, so it simulates with its own input; given back when empty.</summary>
	bool _riderLocked;
	/// <summary>Host: where a VotV grab/pull wants the mass centre, for a moment after each request.</summary>
	Vector3 _pullTo;
	TimeUntil _pullFor;
	static readonly Vector3[] Hubs =
	{
		new( -27.56f, -23.62f, 0 ), new( -27.56f, 23.62f, 0 ),
		new( 27.56f, -23.62f, 0 ), new( 27.56f, 23.62f, 0 )
	};

	const float Cm = UnrealSpace.Scale;
	const int KeyForward = 1, KeyBack = 2, KeyLeft = 4, KeyRight = 8, KeyTurbo = 16, KeyHorn = 32;

	/// <summary>ATV module ids from enum_physicalModules (13, guns, is dead in VotV and left out).</summary>
	public static readonly int[] UpgradeIds = { 8, 9, 10, 11, 12, 14, 15, 16, 17, 18, 19, 33 };

	static readonly Dictionary<int, (string Name, string Mesh)> Upgrades = new()
	{
		[8] = ("Big lights", "newAtv/newAtv_upgrades_betterLights"),
		[9] = ("Reinforced bumper", "newAtv/newAtv_upgrades_impactDamageAbsorber"),
		[10] = ("Solar panel", "atvupgrades/atvupgrades_solarPanels"),
		[11] = ("Belt", "atvupgrades/atvupgrades_seatbelt"),
		[12] = ("Container", "atvupgrades/atvupgrades_storage"),
		[14] = ("Floaties", "newAtv/newAtv_upgrades_floaties"),
		[15] = ("Map", null),
		[16] = ("Radio", "atvupgrades/atvRadio_radio"),
		[17] = ("Air control", "jet/aircontrol"),
		[18] = ("Fly", null),
		[19] = ("Overcharged engine", null),
		[33] = ("Alternator", null),
	};

	public static string UpgradeName( int id ) => Upgrades.TryGetValue( id, out var u ) ? $"ATV {u.Name.ToLowerInvariant()}" : $"module {id}";
	public bool Has( int id ) => id is >= 0 and < 64 && (InstalledUpgrades & (1L << id)) != 0;
	bool Down => Fuel <= 0 || Health <= 0 || Battery <= 0 || _underwater;

	// Vehicle simulation state (§4)
	float _torqAlpha, _rotAlpha, _wheelYaw;
	int _controls, _sentControls = -1;
	bool _inWater, _underwater;
	Vector3 _impactVelocity;
	TimeSince _sinceImpact, _sinceTeleport;
	bool _wasProxy = true;
	// host-side
	bool _wasDown;
	int _hostBits;
	float _energyWaste;

	protected override void OnStart()
	{
		_body = GetComponent<Rigidbody>();
		_seat = GetComponent<BaseChair>();
		previousPosition = WorldPosition;
		// The map spawns it Fixed (host-owned); let a physgun take it over so the holder simulates it instead of
		// fighting the host's snapshots. Whoever owns it runs the vehicle forces below.
		if ( Networking.IsHost && !IsProxy ) GameObject.Network.SetOwnerTransfer( OwnerTransfer.Takeover );
		if ( Networking.IsHost && !IsProxy ) GameObject.Network.SetOrphanedMode( NetworkOrphaned.Host );
		visualParts = GameObject.Children.Where( p => p.Tags.Has("atv-wheel") || p.Tags.Has("atv-handle") )
			.Select( p => (p, p.LocalRotation, p.Tags.Has("atv-wheel"), p.LocalPosition.x > 0) ).ToArray();
		BuildLights();
		BuildHotspots();
	}

	protected override void OnUpdate()
	{
		if ( visualParts == null ) return;
		var moved = WorldPosition - previousPosition;
		var travel = Vector3.Dot( moved, WorldRotation.Forward );
		previousPosition = WorldPosition;
		var speed = Time.Delta > 0 ? moved.Length / Time.Delta : 0;
		EngineAudio( speed );
		wheelSpin = (wheelSpin + travel * 180f / (MathF.PI * 14.34f)) % 360;
		var steering = IsProxy ? Steering : _wheelYaw;
		foreach ( var (part, bind, wheel, steers) in visualParts )
		{
			var turn = Rotation.FromYaw( steers ? steering * (wheel ? 1 : 2) : 0 );
			part.LocalRotation = turn * bind * (wheel ? Rotation.FromPitch( wheelSpin ) : Rotation.Identity);
		}
		ShowUpgrades();
		ShowLights();
		RiderInput();
		UpdateRepair();
		UpdateHud();
		UpdateMap();
	}

	// ---------------------------------------------------------------- audio (§10)

	SoundHandle _driveLoop, _idleLoop, _turboLoop;
	bool _engineOn;
	float _speed, _driveAlpha, _turboAlpha;

	void EngineAudio( float speed )
	{
		var on = _seat.IsValid() && _seat.GetOccupant().IsValid();
		if ( on != _engineOn )
		{
			_engineOn = on;
			if ( on )
			{
				if ( !Down ) VotvAudio.Play( "/Game/audio/effects/newatv_engineStart", WorldPosition, .8f );
				_driveLoop = VotvAudio.Loop( "/Game/audio/effects/newatv_driveLoop", WorldPosition, 0, 1500 );
				_idleLoop = VotvAudio.Loop( "/Game/audio/effects/newatv_brake", WorldPosition, 0, 1200 );
				_turboLoop = VotvAudio.Loop( "/Game/audio/effects/newatv_turbo", WorldPosition, 0, 1500 );
			}
			else
			{
				StopEngine();
				if ( !Down ) VotvAudio.Play( "/Game/audio/effects/newatv_engineStop", WorldPosition, .7f );
			}
		}
		if ( !_engineOn ) return;
		// Teleports and physgun flings produce absurd speeds; clamp and smooth so the turbo never screams.
		_speed = _speed.LerpTo( MathF.Min( speed, 1400 ), Time.Delta * 6 );
		var running = !Down;
		// driveVolumeTL / enginePitchTL: 3 s ramps, played forward while driving / in turbo and reversed after.
		_driveAlpha = _driveAlpha.Approach( running && Driving ? 1 : 0, Time.Delta / 3 );
		_turboAlpha = _turboAlpha.Approach( running && Turbo ? 1 : 0, Time.Delta / 3 );
		if ( _driveLoop != null )
		{
			_driveLoop.Position = WorldPosition;
			VotvAudio.SetLoopVolume( _driveLoop, running ? Lerp( 0, .5f, _driveAlpha * _driveAlpha * _driveAlpha ) : 0 );
			_driveLoop.Pitch = Lerp( .5f, 1, _driveAlpha ) * Lerp( 1, 1.25f, _turboAlpha );
		}
		// audio_car_drive_brake: the engine ticking over while mounted and not throttling.
		if ( _idleLoop != null ) { _idleLoop.Position = WorldPosition; VotvAudio.FadeLoopVolume( _idleLoop, running && !Driving ? .45f : 0, Time.Delta * 1.5f ); }
		// audio_car_turbo (newatv_driveTurbo_Cue → newatv_turbo): turbo while moving.
		if ( _turboLoop != null ) { _turboLoop.Position = WorldPosition; VotvAudio.FadeLoopVolume( _turboLoop, running && Turbo && _speed > 40 ? .6f : 0, Time.Delta * 3 ); _turboLoop.Pitch = Lerp( 1, 1.25f, _turboAlpha ); }
	}

	void StopEngine()
	{
		_driveLoop?.Stop();
		_idleLoop?.Stop();
		_turboLoop?.Stop();
		_driveLoop = _idleLoop = _turboLoop = null;
		_speed = _driveAlpha = _turboAlpha = 0;
	}

	protected override void OnDisabled()
	{
		StopEngine();
		_engineOn = false;
		ClearHud();
	}

	protected override void OnDestroy()
	{
		StopEngine();
		ClearHud();
	}

	static float Lerp( float a, float b, float t ) => a + (b - a) * t;

	/// <summary>UE Ease(EaseInOut, exp).</summary>
	static float EaseInOut( float t, float exp ) => t < .5f ? .5f * MathF.Pow( 2 * t, exp ) : 1 - .5f * MathF.Pow( 2 * (1 - t), exp );

	/// <summary>Body-space Unreal centimetres to s&box local inches (UE +Y is s&box -Y).</summary>
	static Vector3 Body( float x, float y, float z ) => new( x * Cm, -y * Cm, z * Cm );

	// ---------------------------------------------------------------- rider input (§8.6)

	float _zoom;
	bool LocalRider => _seat.IsValid() && _seat.GetOccupant() is { IsProxy: false } rider && rider.IsValid();

	static int LocalBits() =>
		(Input.Down( "Forward" ) ? KeyForward : 0) | (Input.Down( "Backward" ) ? KeyBack : 0) | (Input.Down( "Left" ) ? KeyLeft : 0)
		| (Input.Down( "Right" ) ? KeyRight : 0) | (Input.Down( "Run" ) ? KeyTurbo : 0) | (Input.Keyboard.Down( "ALT" ) ? KeyHorn : 0);

	/// <summary>The seated rider's machine: held keys to the host when they change, plus the brake/lights toggles and zoom.</summary>
	void RiderInput()
	{
		var local = LocalRider;
		_zoom = _zoom.Approach( local && Input.Keyboard.Down( "x" ) ? 1 : 0, Time.Delta / .5f );
		if ( !local ) { _sentControls = -1; return; }
		var bits = LocalBits();
		if ( bits != _sentControls )
		{
			_sentControls = bits;
			RequestControls( bits );
		}
		if ( Input.Pressed( "Jump" ) ) RequestToggle( 0 );
		if ( Input.Keyboard.Pressed( "f" ) ) RequestToggle( 1 );
	}

	int ICameraModifier.CameraOrder => 160;

	/// <summary>atv_zoom: Timeline_0 (0.5 s) eases FOV to a 2.5th.</summary>
	void ICameraModifier.ModifyCamera( CameraComponent camera, ref CameraView view )
	{
		if ( _zoom <= 0 || camera != Scene.Camera || !LocalRider ) return;
		view.FieldOfView = Lerp( view.FieldOfView, view.FieldOfView / 2.5f, EaseInOut( _zoom, 3 ) );
	}

	// ---------------------------------------------------------------- host RPCs

#if VOTV_TRUSTED
	static readonly Attribute[] ToHost = { new Rpc.HostAttribute() };

	/// <summary>Sends (or, for the receiver, resumes) the RPC; false when TypeLibrary can't see the method.</summary>
	bool Relay( string method, Action resume, params object[] args )
	{
		var description = Game.TypeLibrary.GetType<VotvAtv>()?.GetMethod( method );
		if ( description == null ) return false;
		var wrapped = new WrappedMethod
		{
			Object = this, MethodIdentity = description.Identity, MethodName = method, TypeName = typeof( VotvAtv ).FullName,
			Attributes = ToHost, Resume = resume
		};
		__rpc_Wrapper( in wrapped, args );
		return true;
	}
#endif

	/// <summary>The rider's held keys (KeyForward… bits).</summary>
	[Rpc.Host]
	public void RequestControls( int bits )
	{
#if VOTV_TRUSTED
		if ( Relay( nameof( RequestControls ), () => HostControls( bits ), bits ) ) return;
#endif
		HostControls( bits );
	}

	/// <summary>0 = handbrake (Space), 1 = headlights (F).</summary>
	[Rpc.Host]
	public void RequestToggle( int what )
	{
#if VOTV_TRUSTED
		if ( Relay( nameof( RequestToggle ), () => HostToggle( what ), what ) ) return;
#endif
		HostToggle( what );
	}

	/// <summary>Impact damage judged by whichever machine simulates the body.</summary>
	[Rpc.Host]
	public void RequestImpact( float damage )
	{
#if VOTV_TRUSTED
		if ( Relay( nameof( RequestImpact ), () => HostImpact( damage ), damage ) ) return;
#endif
		HostImpact( damage );
	}

	[Rpc.Host]
	public void RequestInstallUpgrade( int id )
	{
#if VOTV_TRUSTED
		if ( Relay( nameof( RequestInstallUpgrade ), () => HostInstall( id ), id ) ) return;
#endif
		HostInstall( id );
	}

	[Rpc.Host]
	public void RequestRefuel( float amount )
	{
#if VOTV_TRUSTED
		if ( Relay( nameof( RequestRefuel ), () => HostRefuel( amount ), amount ) ) return;
#endif
		HostRefuel( amount );
	}

	[Rpc.Host]
	public void RequestRepair( float amount )
	{
#if VOTV_TRUSTED
		if ( Relay( nameof( RequestRepair ), () => HostRepair( amount ), amount ) ) return;
#endif
		HostRepair( amount );
	}

	bool CallerIsRider()
	{
		var rider = _seat.IsValid() ? _seat.GetOccupant() : null;
		return rider.IsValid() && VotvRpcGuard.Caller( Scene ) == rider;
	}

	void HostControls( int bits )
	{
		if ( !Networking.IsHost || !CallerIsRider() ) return;
		_controls = bits & 63;
	}

	void HostToggle( int what )
	{
		if ( !Networking.IsHost || !CallerIsRider() ) return;
		if ( what == 0 )
		{
			Brake = !Brake;
			VotvAudio.PlayNetworked( Brake ? "/Game/audio/effects/leverOn" : "/Game/audio/effects/leverOff", WorldPosition, .8f );
		}
		else if ( what == 1 )
		{
			// Upd Lights: never on with a flat battery.
			LightsOn = !LightsOn && Battery > 0;
			VotvAudio.PlayNetworked( "/Game/audio/effects/flashlight", LightPosition, .5f, .5f );
			if ( LightsOn ) VotvAudio.PlayNetworked( "/Game/audio/effects/button_atvFlashlight", LightPosition );
		}
	}

	void HostImpact( float damage )
	{
		if ( !Networking.IsHost || !float.IsFinite( damage ) || damage <= 0 ) return;
		// Only the machine simulating it may report: the host, or the rider it was handed to.
		var caller = Rpc.Caller;
		if ( caller != null && caller != Connection.Local && caller != GameObject.Network.Owner ) return;
		var old = Health;
		Health = MathF.Max( -1, Health - MathF.Min( damage, 100 ) );
		VotvAudio.PlayNetworked( "/Game/audio/effects/car_damage", WorldPosition );
		if ( Health <= 0 && old > 0 ) Explode();
	}

	/// <summary>V3: health <= 0 from an impact triggers explosion_C at the seat, ejects the rider, pushes nearby physics.</summary>
	void Explode()
	{
		var at = WorldPosition + Vector3.Up * 24;
		VotvAudio.PlayNetworked( "/Game/audio/effects/newatv_engineStop", at );
		VotvAudio.PlayNetworked( "/Game/audio/effects/explosion", at, 1.1f, 1f, 3000 );
		if ( _seat.IsValid() && _seat.GetOccupant() is { } rider && rider.IsValid() )
		{
			var ejectVel = Vector3.Up * 340 + (Vector3.Random.WithZ( 0 ).Normal * 220);
			OnRiderEjected?.Invoke( rider, ejectVel, "The ATV exploded!" );
		}
		if ( _body.IsValid() ) _body.Velocity += Vector3.Up * 180 + Vector3.Random.WithZ( 0 ) * 120;
		foreach ( var hit in Scene.FindInPhysics( new Sphere( at, 220 ) ) )
		{
			if ( hit.GetComponentInParent<Rigidbody>() is { } rb && rb != _body && rb.MotionEnabled )
			{
				var dir = (rb.WorldPosition - at);
				var dist = MathF.Max( 20f, dir.Length );
				rb.ApplyImpulse( (dir / dist + Vector3.Up * .5f) * (rb.Mass * 260f * (1f - dist / 240f)) );
			}
		}
		var local = Scene.GetAllComponents<PlayerController>().FirstOrDefault( p => !p.IsProxy );
		if ( local.IsValid() && local.WorldPosition.Distance( at ) < 180 ) VotvShared.IgniteLocal?.Invoke( 8f );
		// Brief explosion flash light.
		var flashGo = new GameObject( true, "ATV explosion flash" ) { WorldPosition = at + Vector3.Up * 16, NetworkMode = NetworkMode.Never };
		var light = flashGo.AddComponent<PointLight>();
		light.LightColor = new Color( 1f, .55f, .15f ) * 12f;
		light.Radius = 600f;
		_explosionFlash = flashGo;
		_explosionFlashUntil = .35f;
	}

	GameObject _explosionFlash;
	RealTimeUntil _explosionFlashUntil;

	void HostInstall( int id )
	{
		if ( !Networking.IsHost || !Upgrades.ContainsKey( id ) || Has( id ) || !VotvRpcGuard.CallerNear( Scene, WorldPosition, 300 ) ) return;
		InstalledUpgrades |= 1L << id;
		VotvAudio.PlayNetworked( "/Game/audio/effects/drive_in", WorldPosition );
	}

	void HostRefuel( float amount )
	{
		if ( !Networking.IsHost || !float.IsFinite( amount ) || amount <= 0 || !VotvRpcGuard.CallerNear( Scene, WorldPosition, 300 ) ) return;
		if ( Fuel >= 100 ) return;
		Fuel = MathF.Min( 100, MathF.Max( Fuel, 0 ) + amount );
		VotvAudio.PlayNetworked( "/Game/audio/effects/fuel1", FuelboxPosition, 1, .5f );
	}

	void HostRepair( float amount )
	{
		if ( !Networking.IsHost || !float.IsFinite( amount ) || amount <= 0 || !VotvRpcGuard.CallerNear( Scene, WorldPosition, 300 ) ) return;
		if ( Health >= 100 ) return;
		Health = MathF.Min( 100, MathF.Max( Health, 0 ) + amount );
		VotvAudio.PlayNetworked( "/Game/audio/effects/car_fix", WorldPosition );
	}

	/// <summary><c>votv_atv_upgrade &lt;id|all|clear&gt;</c>: fits (or strips) upgrades on the ATV nearest you. Host only.</summary>
	[ConCmd( "votv_atv_upgrade" )]
	public static void UpgradeCommand( string what = "" )
	{
		var log = Sandbox.Internal.GlobalGameNamespace.Log;
		var scene = Game.ActiveScene;
		if ( scene is null || !Networking.IsHost ) { log.Warning( "votv_atv_upgrade: host only." ); return; }
		var player = scene.GetAllComponents<PlayerController>().FirstOrDefault( p => !p.IsProxy );
		var from = player.IsValid() ? player.WorldPosition : scene.Camera?.WorldPosition ?? Vector3.Zero;
		var atv = scene.GetAllComponents<VotvAtv>().OrderBy( a => a.WorldPosition.Distance( from ) ).FirstOrDefault();
		if ( !atv.IsValid() ) { log.Warning( "votv_atv_upgrade: no ATV in this scene." ); return; }
		what = (what ?? "").Trim().ToLowerInvariant();
		if ( what == "all" ) atv.InstalledUpgrades = UpgradeIds.Aggregate( 0L, ( m, id ) => m | (1L << id) );
		else if ( what == "clear" ) atv.InstalledUpgrades = 0;
		else if ( int.TryParse( what, out var id ) && Upgrades.ContainsKey( id ) ) atv.InstalledUpgrades ^= 1L << id;
		else
		{
			log.Info( "votv_atv_upgrade <id|all|clear>; ids: " + string.Join( ", ", UpgradeIds.Select( i => $"{i} {Upgrades[i].Name}" ) ) );
			return;
		}
		VotvAudio.PlayNetworked( "/Game/audio/effects/drive_in", atv.WorldPosition );
		log.Info( "ATV upgrades: " + atv.UpgradeList() );
	}

	string UpgradeList()
	{
		var names = UpgradeIds.Where( Has ).Select( i => Upgrades[i].Name ).ToArray();
		return names.Length == 0 ? "none" : string.Join( ", ", names );
	}

	// ---------------------------------------------------------------- hotspots (fuelbox, Box1 dashboard, container)

	GameObject _containerSpot;
	Vector3 FuelboxPosition => WorldTransform.PointToWorld( Body( 50.76f, 0, 77.82f ) );
	Vector3 LightPosition => WorldTransform.PointToWorld( Body( 125, 0, 50 ) );

	void BuildHotspots()
	{
		GameObject Spot( string name, string label, Vector3 position, Vector3 extent )
		{
			var go = new GameObject( GameObject, true, name ) { NetworkMode = NetworkMode.Never };
			go.LocalPosition = position;
			go.Tags.Add( "votv-usable" );
			var box = go.AddComponent<BoxCollider>();
			box.Scale = extent * 2 * Cm;
			box.IsTrigger = true;
			var point = go.AddComponent<VotvActivationPoint>();
			point.PointName = name;
			point.Label = label;
			point.Target = GameObject;
			return go;
		}
		Spot( "fuelbox", "ATV FUEL", Body( 50.76f, 0, 77.82f ), new Vector3( 8 ) );
		Spot( "Box1", "ATV DASHBOARD", Body( 23, 0, 85 ), new Vector3( 8, 15, 8 ) );
		_containerSpot = Spot( "container", "ATV CONTAINER", Body( -87.31f, 0, 75 ), new Vector3( 22, 32, 17 ) );
		_containerSpot.Enabled = false;
	}

	static VotvItemKind HeldKind => VotvShared.HeldItemKind?.Invoke() ?? VotvItemKind.Generic;
	static bool HoldingRepairTool => HeldKind == VotvItemKind.Wrench
		|| (VotvShared.HeldItemName?.Invoke() is { Length: > 0 } n && (n.Contains( "toolbox", StringComparison.OrdinalIgnoreCase ) || n.Contains( "tool_box", StringComparison.OrdinalIgnoreCase )));
	static int HeldUpgrade => HeldKind == VotvItemKind.Module && VotvShared.HeldModuleId?.Invoke() is { } id && Upgrades.ContainsKey( id ) ? id : 0;

	// V2: timed toolbox/wrench repair (lerp(15, 3, health/100) s).
	PlayerController _repairingPlayer;
	float _repairElapsed, _repairDuration, _repairChime;

	void UpdateRepair()
	{
		if ( _explosionFlash.IsValid() && _explosionFlashUntil <= 0 ) { _explosionFlash.Destroy(); _explosionFlash = null; }
		if ( !_repairingPlayer.IsValid() ) return;
		if ( Health >= 100 || !HoldingRepairTool || _repairingPlayer.WorldPosition.Distance( WorldPosition ) > 150 )
		{
			if ( Health < 100 ) VotvShared.ShowToast( "Repair cancelled." );
			_repairingPlayer = null;
			return;
		}
		_repairElapsed += Time.Delta;
		if ( (_repairChime -= Time.Delta) <= 0 )
		{
			_repairChime = 1.5f;
			VotvAudio.Play( "/Game/audio/effects/car_fix", WorldPosition, .45f, 1.1f );
			var pct = Math.Clamp( (int)(_repairElapsed / MathF.Max( .1f, _repairDuration ) * 100), 0, 99 );
			VotvShared.ShowToast( $"Repairing ATV... {pct}%" );
		}
		if ( _repairElapsed >= _repairDuration )
		{
			_repairingPlayer = null;
			RequestRepair( 100 );
			VotvShared.ShowToast( "Repaired the ATV." );
		}
	}

	string Stats => $"Fuel {MathF.Max( Fuel, 0 ):0}% · Battery {(Battery < 0 ? "empty slot" : $"{Battery:0}%")} · Health {MathF.Max( Health, 0 ):0}%"
		+ $" · Brake {(Brake ? "on" : "off")} · Energy waste {_energyWaste:0.000} u/s · Upgrades: {UpgradeList()}";

	public string ActivationLabel( string pointName ) => pointName switch
	{
		"fuelbox" => $"Fuel: {MathF.Max( Fuel, 0 ):0}% (Use Gas Can to refuel)",
		"container" => "Container",
		_ => HeldUpgrade is > 0 and var id ? (Has( id ) ? "This upgrade is equipped" : $"Install {UpgradeName( id )}")
			: HoldingRepairTool ? $"Repair (Health {MathF.Max( Health, 0 ):0}%, {Lerp( 15, 3, Math.Clamp( Health / 100f, 0, 1 ) ):0.0}s)" : Stats,
	};

	public bool CanActivate( string pointName ) => pointName != "container" || Has( 12 );

	public void Activate( string pointName, PlayerController player )
	{
		switch ( pointName )
		{
			case "fuelbox":
				// V1: drain real fuel from the held GasCan (0..100); empty cans cannot refuel.
				if ( HeldKind != VotvItemKind.GasCan ) VotvShared.ShowToast( $"Fuel: {MathF.Max( Fuel, 0 ):0}%. Hold a Gas Can to refuel." );
				else if ( Fuel >= 100 ) VotvShared.ShowToast( "The tank is full." );
				else
				{
					var needed = MathF.Max( 0f, 100f - MathF.Max( Fuel, 0f ) );
					var (drained, remaining) = VotvShared.DrainHeldFuel?.Invoke( needed ) ?? (needed, 0f);
					if ( drained <= 0 ) VotvShared.ShowToast( "The gas can is empty." );
					else { RequestRefuel( drained ); VotvShared.ShowToast( $"Refuelled +{drained:0}% (Gas can: {remaining:0}% left)" ); }
				}
				return;
			case "container":
				if ( !Has( 12 ) ) return;
				VotvAudio.Play( "/Game/audio/newsounds/effects/metalContainerOpen", WorldPosition );
				VotvShared.OpenContainer?.Invoke( VotvInteract.Trunk( this ) );
				return;
		}
		if ( HeldUpgrade is > 0 and var id )
		{
			if ( Has( id ) ) { VotvShared.ShowToast( "This upgrade is equipped" ); return; }
			VotvShared.ConsumeHeldItem?.Invoke();
			RequestInstallUpgrade( id );
			VotvShared.ShowToast( $"Installed {UpgradeName( id )}" );
		}
		else if ( HoldingRepairTool )
		{
			if ( Health >= 100 ) VotvShared.ShowToast( "The ATV doesn't need repairs." );
			else if ( _repairingPlayer == player ) VotvShared.ShowToast( $"Repairing ATV... {(int)(_repairElapsed / MathF.Max( .1f, _repairDuration ) * 100)}%" );
			else
			{
				// V2: toolboxFixTime = lerp(15, 3, health/100) s.
				_repairingPlayer = player;
				_repairElapsed = 0;
				_repairChime = .2f;
				_repairDuration = Lerp( 15f, 3f, Math.Clamp( Health / 100f, 0f, 1f ) );
				VotvShared.ShowToast( $"Started repairing ATV ({_repairDuration:0.0}s) — stay close..." );
			}
		}
		else VotvShared.ShowToast( Stats );
	}

	// ---------------------------------------------------------------- upgrades' meshes (§2 modulesRoot, §11)

	readonly Dictionary<int, GameObject> _modules = new();
	long _shownUpgrades = -1;

	void ShowUpgrades()
	{
		if ( _shownUpgrades == InstalledUpgrades ) return;
		_shownUpgrades = InstalledUpgrades;
		foreach ( var (id, upgrade) in Upgrades )
		{
			if ( upgrade.Mesh is null ) continue;
			if ( !_modules.TryGetValue( id, out var go ) )
			{
				if ( !Has( id ) ) continue;
				var model = Model.Load( $"mount://votv/meshes/{upgrade.Mesh}.vmdl" );
				if ( model is null || model.IsError ) { _modules[id] = null; continue; }
				// module_* sit at the body origin with no relative transform (objects/ATV modulesRoot).
				go = new GameObject( GameObject, true, $"module {upgrade.Name}" ) { NetworkMode = NetworkMode.Never };
				go.Tags.Add( "atv-module" );
				var renderer = go.AddComponent<ModelRenderer>();
				renderer.Model = model;
				renderer.RenderType = ModelRenderer.ShadowRenderType.Off;
				_modules[id] = go;
			}
			if ( go.IsValid() ) go.Enabled = Has( id );
		}
		if ( _containerSpot.IsValid() ) _containerSpot.Enabled = Has( 12 );
		_lightsStyled = false;
	}

	// ---------------------------------------------------------------- headlights (light_L / light_R)

	readonly List<(SpotLight Beam, PointLight Lens)> _lights = new();
	bool _lightsStyled, _lightsShown;

	void BuildLights()
	{
		foreach ( var (name, y) in new[] { ("light_L", 24f), ("light_R", -24f) } )
		{
			var go = new GameObject( GameObject, false, name ) { NetworkMode = NetworkMode.Never };
			go.LocalPosition = Body( 125, y, 50 );
			go.LocalRotation = Rotation.FromPitch( 10 ); // UE (-10, 0, 0): aimed slightly down
			var beam = go.AddComponent<SpotLight>();
			beam.Shadows = true;
			var lens = new GameObject( go, true, "PointLight" ) { NetworkMode = NetworkMode.Never }.AddComponent<PointLight>();
			lens.Radius = 50 * Cm;
			lens.Attenuation = 10000f / (4.5f * 4.5f);
			lens.LightColor = Color.White * .6f;
			lens.Shadows = false;
			_lights.Add( (beam, lens) );
		}
	}

	void ShowLights()
	{
		if ( !_lightsStyled )
		{
			_lightsStyled = true;
			// updUpgrades: radius 15000, intensity 0.9 / 1.2, cones 35/55 / 45/65, colour cool / warm with big lights.
			var big = Has( 8 );
			foreach ( var (beam, _) in _lights )
			{
				beam.Radius = 15000 * Cm;
				beam.ConeInner = big ? 45 : 35;
				beam.ConeOuter = big ? 65 : 55;
				beam.LightColor = (big ? new Color( 1, .95f, .8f ) : new Color( .8f, .9f, 1 )) * ((big ? 1.2f : .9f) * 3);
			}
		}
		var on = LightsOn && Battery > 0;
		if ( on == _lightsShown ) return;
		_lightsShown = on;
		foreach ( var (beam, _) in _lights )
			if ( beam.IsValid() ) beam.GameObject.Enabled = on;
	}

	// ---------------------------------------------------------------- digital map (upgrade 15, objects/misc/atvMap)

	GameObject _mapRoot;
	Label _mapLabel;
	const string MapCss = """
		.am { width: 100%; height: 100%; background-color: #0b1a10; border: 6px solid #1d221b; flex-direction: column; justify-content: center; align-items: center; font-family: Consolas; color: #7dff9a; }
		.am .big { font-size: 64px; white-space: pre; text-align: center; }
		""";

	void UpdateMap()
	{
		var want = Has( 15 ) && Scene.Camera is { } camera && camera.WorldPosition.Distance( WorldPosition ) < 900;
		if ( !want )
		{
			if ( _mapRoot.IsValid() ) _mapRoot.Destroy();
			_mapRoot = null;
			_mapLabel = null;
			return;
		}
		if ( !_mapRoot.IsValid() )
		{
			// handleAxis (33.07,0,92.61) pitched 20° plus digitalMap (-6.43,0,11.87): about (22.97,0,101.56) on the body.
			_mapRoot = new GameObject( GameObject, true, "ATV digital map" ) { NetworkMode = NetworkMode.Never };
			_mapRoot.LocalPosition = Body( 22.97f, 0, 101.56f );
			// A WorldPanel faces its +X: back at the rider, tilted up like the handlebar.
			_mapRoot.LocalRotation = Rotation.LookAt( new Vector3( -1, 0, .7f ).Normal, Vector3.Up );
			var surface = _mapRoot.AddComponent<Sandbox.WorldPanel>();
			surface.InteractionRange = 0;
			surface.PanelSize = new Vector2( 520, 340 );
			_mapRoot.LocalScale = Vector3.One * (16 * Cm / (surface.PanelSize.x * Sandbox.UI.WorldPanel.ScreenToWorldScale));
		}
		if ( _mapLabel == null && _mapRoot.GetComponent<Sandbox.WorldPanel>()?.GetPanel() is RootPanel root )
		{
			root.StyleSheet.AddInline( MapCss, "votv-atv-map" );
			root.AddClass( "am" );
			_mapLabel = root.Add.Label( "", "big" );
		}
		if ( _mapLabel == null ) return;
		// atvMap shows the ATV's x/100, y/100 (metres) and heading.
		var yaw = (-WorldRotation.Yaw() % 360 + 360) % 360;
		VotvUi.Set( _mapLabel, $"X {WorldPosition.x * .0254f,7:0.0}\nY {-WorldPosition.y * .0254f,7:0.0}\nHDG {yaw:000}°" );
	}

	// ---------------------------------------------------------------- rider HUD (ScreenPanel)

	GameObject _hud;
	Label _hudSpeed, _hudFuel, _hudBattery, _hudHealth;
	Panel _badgeBrake, _badgeLights, _badgeTurbo;
	const string HudCss = """
		.va { font-family: Consolas; color: #e8e8e8; pointer-events: none; }
		.va .dash { position: absolute; right: 20px; bottom: 20px; flex-direction: column; gap: 4px; padding: 8px 12px; background-color: #10130fb8; border: 1px solid #8a8f8266; max-width: 560px; }
		.va .row { flex-direction: row; gap: 10px; align-items: center; }
		.va .speed { font-size: 28px; color: #ffe14a; }
		.va .unit { font-size: 12px; color: #8a8f82; }
		.va .stat { font-size: 15px; }
		.va .stat.low { color: #ff5a4a; }
		.va .badge { padding: 1px 6px; border: 1px solid #8a8f82; color: #8a8f8277; font-size: 12px; }
		.va .badge.on { background-color: #e8e8e8; color: #101010; }
		.va .badge.warn { background-color: #ff5a4a; color: #101010; }
		.va .help { font-size: 11px; color: #b8bdb0; }
		""";

	void UpdateHud()
	{
		if ( !LocalRider ) { ClearHud(); return; }
		if ( !_hud.IsValid() )
		{
			_hud = new GameObject( true, "VotV ATV HUD" ) { NetworkMode = NetworkMode.Never };
			var screen = _hud.AddComponent<ScreenPanel>();
			screen.ZIndex = 96;
			var root = screen.GetPanel();
			root.StyleSheet.AddInline( HudCss, "votv-atv" );
			root.AddClass( "va" );
			var dash = root.Add.Panel( "dash" );
			var top = dash.Add.Panel( "row" );
			_hudSpeed = top.Add.Label( "0", "speed" );
			top.Add.Label( "km/h", "unit" );
			_badgeBrake = top.Add.Label( "BRAKE", "badge" );
			_badgeLights = top.Add.Label( "LIGHTS", "badge" );
			_badgeTurbo = top.Add.Label( "TURBO", "badge" );
			var stats = dash.Add.Panel( "row" );
			_hudFuel = stats.Add.Label( "", "stat" );
			_hudBattery = stats.Add.Label( "", "stat" );
			_hudHealth = stats.Add.Label( "", "stat" );
			dash.Add.Label( "W/S Drive · A/D Steer · Shift Turbo · Space Brake · F Lights · Alt Horn · X Zoom · E Dismount", "help" );
		}
		VotvUi.Set( _hudSpeed, $"{_speed * .0254f * 3.6f:0}" );
		VotvUi.Set( _hudFuel, $"FUEL {MathF.Max( Fuel, 0 ):0}%" );
		VotvUi.Set( _hudBattery, Battery < 0 ? "BATT --" : $"BATT {Battery:0}%" );
		VotvUi.Set( _hudHealth, $"HP {MathF.Max( Health, 0 ):0}%" );
		_hudFuel.SetClass( "low", Fuel < 15 );
		_hudBattery.SetClass( "low", Battery < 15 );
		_hudHealth.SetClass( "low", Health < 25 );
		_badgeBrake.SetClass( "warn", Brake );
		_badgeLights.SetClass( "on", LightsOn && Battery > 0 );
		_badgeTurbo.SetClass( "on", Turbo );
	}

	void ClearHud()
	{
		if ( _hud.IsValid() ) _hud.Destroy();
		_hud = null;
	}

	/// <summary>Frozen, keyframed, physgun-held or otherwise not ours to push: the vehicle forces must stay out of it.</summary>
	bool Handsoff()
	{
		if ( !_body.MotionEnabled || _body.PhysicsBody is not { } body || !body.IsValid() ) return true;
		if ( body.BodyType != PhysicsBodyType.Dynamic || !body.MotionEnabled || !_body.Gravity ) return true;
		// A physgun spin or a VotV grab/flip shows as fast rotation; suspension at those rates only fights the solver.
		return _body.AngularVelocity.Length > 6f;
	}

	/// <summary>
	/// Throws the rider off an overturned or crashed ATV. Judged on the rider's own machine, since only that one can
	/// ragdoll them; the host simulates crashes and notifies the rider's machine.
	/// The belt upgrade (11) keeps them seated through crashes (VotV: no ejection on v &gt; 4 impacts).
	/// </summary>
	void CheckEject()
	{
		var rider = _seat.GetOccupant();
		if ( !rider.IsValid() || rider.IsProxy )
		{
			_tracked = null;
			_overturned = 0;
			return;
		}
		var velocity = _body.Velocity;
		var before = rider == _tracked ? _lastVelocity : velocity;
		_tracked = rider;
		_lastVelocity = velocity;
		_overturned = WorldRotation.Up.z < .35f ? _overturned + Time.Delta : 0;
		if ( !(_ejectReady <= 0) ) return;

		if ( _overturned >= .22f ) Eject( rider, velocity, "ATV flipped!", false );
		// Only a body we simulate and nobody is holding still has a velocity worth judging.
		else if ( !Has( 11 ) && !IsProxy && _body.MotionEnabled && _body.Gravity && before.Length > 380
			&& (velocity - before).Length > 320 && velocity.Length < before.Length )
			Eject( rider, before, "ATV crash!", true );
	}

	void Eject( PlayerController rider, Vector3 momentum, string reason, bool crashed )
	{
		_ejectReady = 1.5f;
		_overturned = 0;

		var right = WorldRotation.Right;
		var from = WorldPosition + Vector3.Up * 8;
		var to = WorldPosition + Vector3.Up * 38 + right * 24;
		var side = Scene.Trace.Sphere( 14, from, to ).IgnoreGameObjectHierarchy( GameObject )
			.IgnoreGameObjectHierarchy( rider.GameObject ).Run();
		var spot = side.Hit && !side.StartedSolid ? side.EndPosition : to;
		var ground = Scene.Trace.Ray( spot + Vector3.Up * 24, spot ).IgnoreGameObjectHierarchy( GameObject )
			.IgnoreGameObjectHierarchy( rider.GameObject ).Run();
		if ( ground.Hit && !ground.StartedSolid ) spot = ground.HitPosition + Vector3.Up * 2;

		var launch = (momentum * .85f).ClampLength( 700 ) + Vector3.Up * 180;
		if ( !crashed ) launch += right.WithZ( 0 ) * 80;
		var heading = momentum.WithZ( 0 );
		if ( heading.Length < 60 ) heading = WorldRotation.Forward.WithZ( 0 );
		var yaw = heading.Length > .1f ? Rotation.LookAt( heading.Normal ).Yaw() : rider.EyeAngles.yaw;

		// The chair's own two exits: only the host may eject outright, a client has to ask it.
		if ( Networking.IsHost ) _seat.Eject( rider );
		else _seat.AskToLeave( rider );
		rider.WorldPosition = spot;
		rider.WorldRotation = Rotation.FromYaw( yaw );
		rider.EyeAngles = new Angles( 0, yaw, 0 );
		rider.Transform.ClearInterpolation();
		if ( rider.Body.IsValid() ) rider.Body.Velocity = launch;
		VotvAudio.PlayNetworked( "atv_bump", spot, .8f );
		OnRiderEjected?.Invoke( rider, launch, reason );
	}

	// ---------------------------------------------------------------- spawning

	const string MeshRoot = "mount://votv/meshes/newAtv/";

	/// <summary>
	/// A new ATV built like the map's, copying the looks of one already in the scene when there is one. Host only when
	/// networked. Null if the model can't be loaded.
	/// </summary>
	public static GameObject SpawnAt( Scene scene, Vector3 position, Rotation rotation, Guid restoredId = default )
	{
		var template = scene.GetAllComponents<VotvAtv>().FirstOrDefault( a => a.GetComponent<ModelCollider>()?.Model is { IsError: false } );
		var chassis = template.IsValid() ? template.GetComponent<ModelCollider>().Model : Model.Load( MeshRoot + "newAtv_body.vmdl" );
		if ( chassis is null || chassis.IsError ) return null;

		using var scope = scene.Push();
		var go = new GameObject( false, "ATV" ) { NetworkMode = NetworkMode.Object };
		if ( restoredId != Guid.Empty ) VotvSave.MarkId( go, restoredId );
		go.WorldTransform = new Transform( position, rotation, template.IsValid() ? template.WorldScale : Vector3.One );

		var renderer = go.AddComponent<ModelRenderer>();
		renderer.Model = chassis;
		if ( template.IsValid() && template.GetComponent<ModelRenderer>() is { } painted )
			for ( var slot = 0; slot < painted.Materials.Count; slot++ )
				if ( painted.Materials.GetOverride( slot ) is { } material ) renderer.Materials.SetOverride( slot, material );
		go.AddComponent<ModelCollider>().Model = chassis;

		var physics = go.AddComponent<Rigidbody>();
		physics.MassOverride = 600;
		physics.OverrideMassCenter = true;
		physics.MassCenterOverride = Vector3.Down * 4;
		physics.LinearDamping = 0.25f;
		physics.AngularDamping = 0.8f;

		var chair = go.AddComponent<BaseChair>();
		GameObject Anchor( string name, Vector3 local )
		{
			var anchor = new GameObject( go, true, name );
			anchor.LocalPosition = local;
			return anchor;
		}
		chair.SeatPosition = Anchor( "Saddle", new Vector3( -10, 0, 35 ) );
		chair.EyePosition = Anchor( "Rider eyes", new Vector3( -10, 0, 53 ) );
		chair.ExitPoints = new[] { Anchor( "Dismount left", new Vector3( 0, 48, 8 ) ), Anchor( "Dismount right", new Vector3( 0, -48, 8 ) ) };
		chair.TooltipTitle = "Ride ATV";
		chair.TooltipDescription = "W/S drive, Shift turbo, Space handbrake, F lights, Alt horn, X zoom.";

		if ( template.IsValid() ) CopyParts( template, go );
		else BuildParts( go );

		go.AddComponent<VotvAtv>();
		var meta = go.AddComponent<VotvPropMeta>();
		(meta.ActorName, meta.ActorClass, meta.DisplayName, meta.Kind, meta.CanCollect, meta.Weight) = ("ATV", "ATV_C", "ATV", VotvItemKind.Atv, false, 600);
		meta.ModelPath = chassis.ResourcePath;
		go.Enabled = true;

		if ( Networking.IsHost )
		{
			if ( Networking.IsActive ) go.NetworkSpawn();
			go.Network.SetOwnerTransfer( OwnerTransfer.Takeover );
			go.Network.SetOrphanedMode( NetworkOrphaned.Host );
		}
		return go;
	}

	/// <summary>The chassis's own meshes (wheels, handlebar); riders, trunk, radio and fitted upgrades are left behind.</summary>
	static void CopyParts( VotvAtv template, GameObject go )
	{
		foreach ( var part in template.GameObject.Children.ToArray() )
		{
			if ( part.Tags.Has( "atv-module" ) ) continue;
			var model = part.GetComponent<ModelRenderer>( true )?.Model;
			if ( model?.ResourcePath.Contains( "newAtv_", StringComparison.OrdinalIgnoreCase ) != true ) continue;
			// The template's wheels may be mid-spin and steered; start from the rotation it was built with.
			var rest = template.visualParts?.FirstOrDefault( v => v.Part == part );
			var local = part.LocalTransform;
			if ( rest is { } found && found.Part == part ) local = local.WithRotation( found.Bind );
			var copy = part.Clone();
			copy.SetParent( go, false );
			copy.LocalTransform = local;
		}
	}

	/// <summary>The four wheels and handlebar where docs/atv.md §2 puts them, for a scene without an ATV to copy.</summary>
	static void BuildParts( GameObject go )
	{
		void Part( string mesh, string tag, Vector3 position, Rotation rotation )
		{
			var model = Model.Load( $"{MeshRoot}{mesh}.vmdl" );
			if ( model is null || model.IsError ) return;
			var part = new GameObject( go, true, mesh );
			part.LocalPosition = position;
			part.LocalRotation = rotation;
			part.Tags.Add( tag );
			part.AddComponent<ModelRenderer>().Model = model;
		}
		foreach ( var hub in Hubs )
			Part( hub.y > 0 ? "newAtv_parts_wheel_L" : "newAtv_parts_wheel_R", "atv-wheel", hub, Rotation.Identity );
		Part( "newAtv_parts_handle", "atv-handle", new Vector3( 13.02f, 0, 36.46f ), Rotation.FromPitch( -20 ) );
	}

	/// <summary>Puts a new ATV on the ground in front of the local player, side on.</summary>
	[ConCmd( "votv_spawn_atv" )]
	public static void SpawnInFront()
	{
		var scene = Game.ActiveScene;
		var player = scene?.GetAllComponents<PlayerController>().FirstOrDefault( p => !p.IsProxy );
		if ( !player.IsValid() ) { Sandbox.Internal.GlobalGameNamespace.Log.Warning( "votv_spawn_atv: there's no local player." ); return; }

		var eye = player.EyeTransform;
		var forward = eye.Forward.WithZ( 0 );
		forward = forward.Length > .1f ? forward.Normal : player.WorldRotation.Forward.WithZ( 0 ).Normal;
		var ahead = scene.Trace.Ray( eye.Position, eye.Position + forward * 170 ).Radius( 8 )
			.IgnoreGameObjectHierarchy( player.GameObject ).Run();
		// Side on, it reaches about 28 in toward us and away; closer than this it would land in the wall or in us.
		var distance = ahead.Hit ? ahead.Distance - 30 : 170;
		if ( distance < 52 ) { VotvShared.ShowToast( "Not enough room for an ATV here." ); return; }
		var point = eye.Position + forward * distance;
		var ground = scene.Trace.Ray( point, point + Vector3.Down * 600 ).IgnoreGameObjectHierarchy( player.GameObject ).Run();
		// Wheel centres sit at the origin; this is just above where the suspension holds it.
		if ( ground.Hit ) point = ground.HitPosition + Vector3.Up * 18;
		var yaw = eye.Rotation.Yaw() + 90;

		// Only the host can create a networked vehicle; a client asks it (VotvWorldSync checks the spot and the count).
		if ( !Networking.IsHost )
		{
			if ( VotvWorldSync.Find( scene ) is not { } sync ) { VotvShared.ShowToast( "No VotV map systems to ask for an ATV." ); return; }
			sync.RequestSpawnAtv( point, yaw );
			VotvShared.ShowToast( "Asked the host for an ATV" );
			return;
		}
		if ( HostSpawn( scene, point, yaw ) is null ) VotvShared.ShowToast( $"Couldn't spawn an ATV (no model, or already {MaxInScene})." );
		else VotvShared.ShowToast( "Spawned ATV" );
	}

	/// <summary>Most ATVs a scene may hold, so spawn requests can't flood the lobby.</summary>
	public const int MaxInScene = 8;

	/// <summary>Host: a new networked ATV at a ground point, with the spawn sound for everyone. Null if refused.</summary>
	internal static GameObject HostSpawn( Scene scene, Vector3 point, float yaw )
	{
		if ( !Networking.IsHost || scene.GetAllComponents<VotvAtv>().Count() >= MaxInScene ) return null;
		var go = SpawnAt( scene, point, Rotation.FromYaw( yaw ) );
		if ( go is null ) return null;
		VotvAudio.PlayNetworked( "pickup", point );
		return go;
	}

	// ---------------------------------------------------------------- network ownership, grab and flip

	// Keep the ridden ATV on the host. Empty vehicles can still be moved by Sandbox's physgun.
	void HostSyncOwner()
	{
		if ( !Networking.IsHost || !GameObject.Network.Active ) return;
		var ridden = _seat.GetOccupant().IsValid();
		if ( ridden == _riderLocked ) return;
		_riderLocked = ridden;
		if ( ridden && IsProxy ) GameObject.Network.DropOwnership();
		GameObject.Network.SetOwnerTransfer( ridden ? OwnerTransfer.Fixed : OwnerTransfer.Takeover );
	}

	/// <summary>
	/// A VotV-mode grab: <paramref name="flip"/> sets it back on its wheels; otherwise it drags the mass centre toward
	/// <paramref name="targetPos"/> for a moment (clients repeat this while they hold it). The host does both, so a client
	/// never has to own the ATV to move it.
	/// </summary>
	[Rpc.Host]
	public void RequestFlipOrPull( Vector3 targetPos, bool flip )
	{
#if VOTV_TRUSTED
		var method = Game.TypeLibrary.GetType<VotvAtv>()?.GetMethod( nameof( RequestFlipOrPull ) );
		if ( method == null ) { if ( Networking.IsHost ) HostFlipOrPull( targetPos, flip ); return; }
		var wrapped = new WrappedMethod
		{
			Object = this, MethodIdentity = method.Identity, MethodName = nameof( RequestFlipOrPull ), TypeName = typeof( VotvAtv ).FullName,
			Attributes = new Attribute[] { new Rpc.HostAttribute() }, Resume = () => HostFlipOrPull( targetPos, flip )
		};
		__rpc_Wrapper( in wrapped, targetPos, flip );
#else
		HostFlipOrPull( targetPos, flip );
#endif
	}

	void HostFlipOrPull( Vector3 targetPos, bool flip )
	{
		if ( !Networking.IsHost || !_body.IsValid() || !_seat.IsValid() || _seat.GetOccupant().IsValid() ) return;
		var caller = VotvRpcGuard.Caller( Scene );
		if ( !caller.IsValid() || caller.WorldPosition.Distance( WorldPosition ) > 300 || targetPos.Distance( WorldPosition ) > 300 ) return;
		// A physgun took it over: take it back, it's the host's to move while nobody rides.
		if ( IsProxy ) GameObject.Network.DropOwnership();
		if ( IsProxy ) return;
		if ( !flip )
		{
			_pullTo = targetPos;
			_pullFor = .3f;
			_body.Sleeping = false;
			return;
		}
		// Placing it is reliable at any mass, unlike torquing 600 kg off its back.
		var position = WorldPosition;
		var ground = Scene.Trace.Ray( position + Vector3.Up * 40, position + Vector3.Down * 120 )
			.IgnoreGameObjectHierarchy( GameObject ).IgnoreGameObjectHierarchy( caller.GameObject ).Run();
		var forward = WorldRotation.Forward.WithZ( 0 );
		if ( forward.Length < .1f ) forward = WorldRotation.Up.WithZ( 0 );
		WorldRotation = Rotation.LookAt( forward.Length < .1f ? Vector3.Forward : forward.Normal, Vector3.Up );
		WorldPosition = (ground.Hit ? ground.HitPosition : position) + Vector3.Up * 28;
		Transform.ClearInterpolation();
		_body.Velocity = Vector3.Zero;
		_body.AngularVelocity = Vector3.Zero;
		_body.Sleeping = false;
		_sinceTeleport = 0;
		VotvAudio.PlayNetworked( "atv_bump", WorldPosition );
	}

	/// <summary>Drags the mass centre toward the grab target, flat, capped above the parked wheels' grip (about 0.9 g).</summary>
	void Pull()
	{
		var center = _body.PhysicsBody.MassCenter;
		var offset = (_pullTo - center).WithZ( 0 );
		if ( offset.Length > 200 ) { _pullFor = 0; return; }
		var wanted = (offset * 3).ClampLength( 130 );
		var push = ((wanted - _body.Velocity.WithZ( 0 )) * 12).ClampLength( 1300 );
		_body.Sleeping = false;
		_body.ApplyForceAt( center, push * _body.Mass );
	}

	// ---------------------------------------------------------------- resources (§5), host only

	bool InWater( Vector3 point ) => Scene.FindInPhysics( new Sphere( point, 4 ) ).Any( g => g.Tags.Has( "water" ) );

	/// <summary>Host, every tick: isDrive/turbo from the rider's keys, fuel and battery drain, solar charge, runout.</summary>
	void HostResources( PlayerController rider, float dt )
	{
		if ( !Networking.IsHost ) return;
		var driven = rider.IsValid();
		var bits = driven ? (rider.IsProxy ? _controls : LocalBits()) : 0;
		if ( !driven ) _controls = 0;
		_underwater = InWater( WorldTransform.PointToWorld( new Vector3( 0, 0, 24 ) ) ) && !Has( 14 );
		var down = Down;
		var forward = (bits & KeyForward) != 0;
		var back = (bits & KeyBack) != 0;
		Driving = driven && (forward || back) && !Brake && !down;
		// simulate_turbo: refused while blocked or reversing.
		Turbo = driven && (bits & KeyTurbo) != 0 && !back && !Brake && !down;

		// Horn (atv_honk): atvHorn_in on press, atvHorn_out on release, at the fuelbox.
		var horn = (bits & KeyHorn) != 0;
		if ( horn != ((_hostBits & KeyHorn) != 0) )
			VotvAudio.PlayNetworked( horn ? "/Game/audio/effects/atvHorn_in" : "/Game/audio/effects/atvHorn_out", FuelboxPosition );
		_hostBits = bits;

		// 37705: fuel -= dt * (turbo ? 0.2 : 0.1) * diff_fuel (normal difficulty 1.0).
		if ( Driving ) Fuel = MathF.Max( 0, Fuel - dt * (Turbo ? .2f : .1f) );

		// 33562: battery drain.
		_energyWaste = 0;
		if ( Battery > 0 )
		{
			var b = dt / 20;
			var lights = LightsOn ? b / (Has( 8 ) ? 5 : 2.5f) : 0;
			var turbo = Turbo ? b / (Has( 33 ) ? 6 : 4) : 0;
			var engine = Has( 33 ) ? 0 : (driven ? b / 10 : 0) + (Driving ? b / 8 : 0);
			var waste = (engine + turbo) * (Has( 19 ) ? 2 : 1) + lights;
			Battery = Math.Clamp( Battery - waste, 0, 100 );
			_energyWaste = waste / dt;
		}
		// 43515: solar charge while parked under the sun (fuel's `empty = false` bug not copied).
		if ( Has( 10 ) && !driven && Battery is >= 0 and < 100 && SunHeight() is { } sun )
			Battery = MathF.Min( 100, Battery + dt / 30 * MathF.Max( sun * 2 - 1, 0 ) );
		if ( Battery <= 0 && LightsOn ) LightsOn = false;

		down = Down;
		if ( down && !_wasDown && driven ) VotvAudio.PlayNetworked( "/Game/audio/effects/newatv_engineStop", WorldPosition );
		_wasDown = down;

		// V1: world prop_gascan overlapping fuelbox transfers min(canFuel, 100 - Fuel) once per overlap.
		if ( Fuel < 100 && (_fuelOverlapCheck -= dt) <= 0 )
		{
			_fuelOverlapCheck = .4f;
			var seen = new HashSet<GameObject>();
			foreach ( var hit in Scene.FindInPhysics( new Sphere( FuelboxPosition, 18 ) ) )
			{
				var meta = hit.GetComponentInParent<VotvPropMeta>();
				if ( !meta.IsValid() || meta.Kind != VotvItemKind.GasCan || !seen.Add( meta.GameObject ) ) continue;
				if ( !_overlappingCans.Add( meta.GameObject ) ) continue;
				float canFuel = meta.Opened ? Math.Clamp( meta.UsesLeft, 0, 100 ) : (meta.UsesLeft > 0 ? Math.Clamp( meta.UsesLeft, 0, 100 ) : 100f);
				float add = MathF.Min( canFuel, MathF.Max( 0f, 100f - MathF.Max( Fuel, 0f ) ) );
				if ( add <= 0 ) continue;
				Fuel = MathF.Min( 100f, MathF.Max( Fuel, 0f ) + add );
				meta.Opened = true;
				meta.UsesLeft = (int)MathF.Round( MathF.Max( 0f, canFuel - add ) );
				VotvAudio.PlayNetworked( "/Game/audio/effects/fuel1", FuelboxPosition, 1, .5f );
			}
			_overlappingCans.RemoveWhere( g => !g.IsValid() || !seen.Contains( g ) );
		}
	}

	float _fuelOverlapCheck;
	readonly HashSet<GameObject> _overlappingCans = new();

	/// <summary>sin(sun elevation) when the sun reaches the ATV unblocked, else null.</summary>
	float? SunHeight()
	{
		if ( Scene.GetAllComponents<DirectionalLight>().FirstOrDefault() is not { } sun ) return null;
		var toSun = -sun.WorldRotation.Forward;
		if ( toSun.z <= 0 ) return null;
		var from = WorldTransform.PointToWorld( Body( 0, 0, 100 ) ) + Vector3.Random * (50 * Cm);
		var blocked = Scene.Trace.Ray( from, from + toSun * (5000 * Cm) ).IgnoreGameObjectHierarchy( GameObject )
			.WithoutTags( "trigger", "water", "player" ).Run();
		return blocked.Hit ? null : toSun.z;
	}

	// ---------------------------------------------------------------- driving (§3, §4)

	/// <summary>Steering (38776, 38079): keys ease into rotAlpha; the lock narrows from 45° to 15° with front-wheel spin.</summary>
	void Steer( int bits, float wheelDegrees, float dt )
	{
		var input = ((bits & KeyLeft) != 0 ? 1 : 0) - ((bits & KeyRight) != 0 ? 1 : 0);
		var keys = _rotAlpha.Approach( input, 30 * dt );
		_rotAlpha += (keys - _rotAlpha) * Math.Clamp( dt * 15, 0, 1 );
		var maxA = Lerp( 45, 15, Math.Clamp( wheelDegrees / 5000, 0, 1 ) );
		_wheelYaw = _rotAlpha * maxA * .5f;
	}

	/// <summary>A front wheel's spin in deg/s for a ground speed in in/s (VotV r = 35 cm).</summary>
	static float WheelDegrees( float speed ) => MathF.Abs( speed ) / (35 * Cm) * (180 / MathF.PI);

	protected override void OnFixedUpdate()
	{
		if ( !_body.IsValid() || !_seat.IsValid() ) return;
		HostSyncOwner();
		var rider = _seat.GetOccupant();
		var dt = MathF.Max( Time.Delta, 0.001f );
		HostResources( rider, dt );
		// Before the guards below: a rolling ATV is "hands off", and a client rider's ATV is a proxy.
		CheckEject();
		if ( IsProxy )
		{
			_wasProxy = true;
			// The host shows a client rider's handlebar to everyone else from the keys it was sent.
			if ( Networking.IsHost ) { Steer( _controls, 0, dt ); Steering = _wheelYaw; }
			return;
		}
		if ( _pullFor > 0 && !rider.IsValid() && _body.PhysicsBody.IsValid() ) Pull();
		if ( Handsoff() ) { _impactVelocity = _body.Velocity; return; }
		if ( _lastRider != rider )
		{
			if ( rider.IsValid() ) _body.Sleeping = false;
			else _body.AngularDamping = .8f;
			_lastRider = rider;
		}
		if ( _body.Sleeping ) { _impactVelocity = Vector3.Zero; return; }
		JudgeImpact();

		var bits = rider.IsValid() ? (rider.IsProxy ? _controls : LocalBits()) : 0;
		var forwardKey = (bits & KeyForward) != 0;
		var backKey = (bits & KeyBack) != 0;
		var driven = rider.IsValid();
		_inWater = InWater( WorldPosition );
		_underwater = InWater( WorldTransform.PointToWorld( new Vector3( 0, 0, 24 ) ) ) && !Has( 14 );
		var blocked = Brake || Down;
		var turbo = (bits & KeyTurbo) != 0 && !backKey && !blocked;
		var speedDefault = Has( 19 ) ? 2000f : 1500f;
		var speedTurbo = Has( 19 ) ? 5000f : 2250f;
		var vForwardBody = Vector3.Dot( _body.Velocity, WorldRotation.Forward );
		var frontSpin = WheelDegrees( vForwardBody );

		Steer( bits, frontSpin, dt );
		Steering = _wheelYaw;
		if ( Brake ) _torqAlpha = 0;

		// fly upgrade (33299): holding the horn cancels gravity.
		if ( driven && Has( 18 ) && (bits & KeyHorn) != 0 ) _body.ApplyForce( -Scene.PhysicsWorld.Gravity * _body.Mass );

		if ( !blocked )
		{
			// 34881: the speed target drops a fifth while turning; torqAlpha ramps at 1000/s (2000/s when above |thr|).
			var speed = turbo ? speedTurbo : speedDefault;
			var turning = (bits & (KeyLeft | KeyRight)) != 0;
			var vmax = turning ? MathF.Max( speed / 1.25f, 1000 ) : speed;
			var thr = (forwardKey ? 1 : 0) - (backKey ? 1 : 0);
			var rate = _torqAlpha > MathF.Abs( thr ) ? 2000 : 1000;
			_torqAlpha = _torqAlpha.Approach( thr * vmax, rate * dt );
		}

		// Scale suspension & traction from the body's mass and timestep so explicit integration stays stable
		var mass = MathF.Max( _body.Mass, 100f );
		var wheelMass = mass * 0.25f;
		var gravity = 800f;
		var restLoad = wheelMass * gravity;
		var springK = restLoad / 4.0f; // 4 in static sag at wheel radius 14.34 in
		var damperC = 0.65f * 2f * MathF.Sqrt( springK * wheelMass );
		var maxLoad = restLoad * 2.5f;
		// applyWheelTorque: 75·|tA|^0.98, calibrated so the stock 1500 target gives the old 1.6 g-per-wheel push, over the
		// front-wheel governor (knee 2000 deg/s, 4000 in turbo; torque halves every 500 deg/s above it).
		var govern = 1 + MathF.Max( frontSpin - (turbo ? 4000 : 2000), 0 ) / 500;
		var drivePush = !blocked && driven ? MathF.Sign( _torqAlpha ) * restLoad * 1.6f * MathF.Pow( MathF.Abs( _torqAlpha ) / 1500, .98f ) / govern : 0;

		var up = WorldRotation.Up;
		var grounded = false;
		foreach ( var localHub in Hubs )
		{
			var hub = WorldTransform.PointToWorld( localHub );
			var hit = Scene.Trace.Ray( hub + up * 4f, hub - up * 18f ).IgnoreGameObjectHierarchy( GameObject ).WithoutTags( "water" ).Run();
			if ( !hit.Hit || Vector3.Dot( hit.Normal, up ) < 0.3f ) continue;
			grounded = true;

			var compression = MathF.Max( 0f, 22f - hit.Distance );
			var velocity = _body.GetVelocityAtPoint( hub );
			var normalLoad = Math.Clamp( compression * springK - Vector3.Dot( velocity, up ) * damperC, 0f, maxLoad );

			var rear = localHub.x <= 0;
			var wheel = WorldRotation * Rotation.FromYaw( rear ? 0 : _wheelYaw );
			var forward = Vector3.VectorPlaneProject( wheel.Forward, hit.Normal ).Normal;
			var side = Vector3.Cross( hit.Normal, forward );

			// Cap lateral grip and braking to what stops velocity in a tick so damping can never self-excite
			var vSide = Vector3.Dot( velocity, side );
			var maxSide = MathF.Min( normalLoad * 0.9f, wheelMass * MathF.Abs( vSide ) / dt * 0.45f );
			var grip = -MathF.Sign( vSide ) * maxSide;

			var vForward = Vector3.Dot( velocity, forward );
			// Coasting wheels freewheel (VotV damping 0 off-throttle); a little rolling resistance stops endless creep.
			var rolling = -MathF.Sign( vForward ) * MathF.Min( MathF.Abs( vForward ) * wheelMass * .15f, restLoad * .08f );
			float drive;
			if ( rear && Brake )
			{
				// The handbrake locks the rear axle only (ax_BR1/BL1 swing limited to 1°); the fronts stay free.
				var maxBrake = MathF.Min( normalLoad * 0.9f, wheelMass * MathF.Abs( vForward ) / dt * 0.45f );
				drive = -MathF.Sign( vForward ) * maxBrake;
			}
			else if ( rear && drivePush != 0 ) drive = Math.Clamp( drivePush, -normalLoad * 0.95f, normalLoad * 0.95f );
			else drive = rolling;

			// Bound each wheel's push so one bad contact (spawned inside geometry, dropped by a physgun) can't spike the body.
			var traction = side * grip + forward * drive;
			if ( traction.Length > maxLoad ) traction = traction.Normal * maxLoad;
			_body.ApplyForceAt( hub, up * normalLoad );
			_body.ApplyForceAt( hub - up * 6f, traction );
		}

		if ( driven && !blocked )
		{
			var h = _body.Velocity.WithZ( 0 ).Length;
			if ( grounded )
			{
				// 30468: downforce 0.75·h/2 as an acceleration along -up (cm/s² ∝ cm/s, so the ratio holds in inches).
				_body.ApplyForce( -up * (.375f * h * mass) );
				_body.AngularDamping = Lerp( 1, 5, Math.Clamp( h / Cm / 2000, 0, 1 ) );
			}
			else _body.AngularDamping = .1f;

			// Floaties (14) in water: yaw set from the handlebar (35489) and the hull pushed along by torqAlpha (§4.1).
			if ( _inWater && Has( 14 ) )
			{
				_body.AngularVelocity = _body.AngularVelocity.WithZ( (_rotAlpha * 50).DegreeToRadian() );
				if ( WheelDegrees( vForwardBody ) < (turbo ? 4000 : 2000) )
					_body.ApplyForce( WorldRotation.Forward.WithZ( 0 ).Normal * (_torqAlpha * Cm * mass) );
			}

			// Air control (17): W/S pitch and A/D yaw at 100 deg/s² while airborne (turnForce -100).
			if ( Has( 17 ) && !grounded && !_inWater )
			{
				var pitchIn = (forwardKey ? 1 : 0) - (backKey ? 1 : 0);
				var yawIn = ((bits & KeyRight) != 0 ? 1 : 0) - ((bits & KeyLeft) != 0 ? 1 : 0);
				_body.AngularVelocity += (-WorldRotation.Right * pitchIn - up * yawIn) * (100f.DegreeToRadian() * dt);
			}
		}
	}

	/// <summary>
	/// impulse(J) (24217) on the machine simulating the body: VotV's v = |J|/500000 on its 2000 kg hull is a change of
	/// speed over 250 cm/s; above 1 it costs v·2 health, times the bumper's clamp(dot(Ĵ, forward), 0, 1). Debounced 0.1 s.
	/// </summary>
	void JudgeImpact()
	{
		var velocity = _body.Velocity;
		var change = velocity - _impactVelocity;
		_impactVelocity = velocity;
		if ( _wasProxy || _sinceTeleport < .5f ) { _wasProxy = false; return; }
		// Gravity alone adds about 16 in/s a tick; take it out so a fall is judged by the landing only.
		change -= Scene.PhysicsWorld.Gravity * Time.Delta;
		var v = change.Length / Cm / 250;
		if ( v <= 1 || _sinceImpact < .1f ) return;
		_sinceImpact = 0;
		var damage = v * 2 * (Has( 9 ) ? Math.Clamp( Vector3.Dot( change.Normal, WorldRotation.Forward ), 0, 1 ) : 1);
		if ( damage > 0 ) RequestImpact( damage );
	}
}
