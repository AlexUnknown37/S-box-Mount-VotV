using System;

namespace Votv;

#if VOTV_TRUSTED
public sealed partial class VotvCremator : Sandbox.Internal.IUpdateSubscriber, Sandbox.Internal.IFixedUpdateSubscriber { }
#endif

/// <summary>
/// VotV's cremator_C, from ExecuteUbergraph_cremator. The handle ("Activate") refuses while the door is open ("The door
/// is open"), else closes and locks the door (setClosed) and sets @isActive; using it again turns it off as the handle
/// swings back. Each tick @windup moves by dt/10 towards on/off; audio_burn (crematorLoop) plays while closed at volume
/// lerp(0.5, 3, windup), firelight shows at lerp(0, 1500, windup³). Everything in the "burning" box loses
/// dt·windup health, health = (volume/100 · burnResistance + 1); when burnt it is destroyed and adds health · fuelMult
/// · 0.5 to @gasAmount. The gas valve toggles @pouring: every 0.25 s @pourRate (1) gas runs out of the nozzle into a can
/// standing there (or is spilled). Info shows "INFO: Active: [..] Gas amount: ..". When @windup is back at 0 the door
/// unlocks (setClosed(false)).
/// </summary>
/// <remarks>
/// shortcut: calcFlamability (physical material) and lib "Get Volume" aren't decoded: burnResistance 1 and fuelMult
/// 0.01 (addObject's defaults) for everything, volume from the model bounds in cm³; upgrade once lib is dumped.
/// Fireballs, the erie plush banging and player burns are left out.
/// </remarks>
[Title( "VotV Cremator" ), Category( "Voices of the Void" ), Icon( "local_fire_department" )]
public sealed partial class VotvCremator : Component, IVotvActivatable
{
	public const float WindupTime = 10, PourInterval = 0.25f, PourRate = 1, FuelMult = 0.01f, HandleTime = 1;
	const string BurnLoop = "/Game/audio/effects/crematorLoop", PourLoop = "/Game/audio/effects/waterRiverLoop",
		HandleSound = "/Game/audio/effects/door0_open";

	[Property] public VotvHingeDoor Door { get; set; }
	[Property] public GameObject Handle { get; set; }
	[Property] public PointLight Fire { get; set; }
	[Property] public Color FireColor { get; set; }
	/// <summary>How far past full brightness the pak's 1500 drives the light (it saturates early).</summary>
	[Property] public float FireGain { get; set; } = 1;
	/// <summary>The "burning" box: centre/rotation in world space and half size (inches).</summary>
	[Property] public Transform Chamber { get; set; }
	[Property] public Vector3 ChamberExtents { get; set; }
	[Property] public Vector3 BurnSoundPosition { get; set; }
	[Property] public Vector3 Nozzle { get; set; }

#pragma warning disable CS0618 // This DLL has no generated Sync setter; Query polling lets the engine observe changes.
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public bool Burning { get; set; }
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public bool Closed { get; set; }
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public bool Pouring { get; set; }
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public float Windup { get; set; }
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public float GasAmount { get; set; }
	/// <summary>Handle pulled (0..1 target); it swings there over <see cref="HandleTime"/>.</summary>
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public bool HandleDown { get; set; }
#pragma warning restore CS0618

	readonly Dictionary<GameObject, float> _health = new();
	readonly Dictionary<GameObject, float> _fuel = new();
	Rotation _handleRest;
	float _handle;
	TimeUntil _leverDone, _nextPour, _nextCollect;
	bool _lever;
	SoundHandle _burn, _pour;
	bool _started;

	protected override void OnStart()
	{
		if ( Handle.IsValid() ) _handleRest = Handle.WorldRotation;
		_handle = HandleDown ? 1 : 0;
		_started = true;
	}

	// ---------------------------------------------------------------- activation points

	public string ActivationLabel( string pointName ) => pointName switch
	{
		"handle" => "Activate",
		"gasValve" => $"Toggle gas output [{(Pouring ? "Open" : "Closed")}]",
		"info" => InfoText,
		_ => pointName,
	};

	string InfoText => $"INFO: Active: [{(Windup <= 0 ? (Burning ? "True" : "False") : "In Process")}] · Gas amount: {GasAmount:0.0}";

	public bool CanActivate( string pointName ) => pointName is "handle" or "gasValve" or "info";

	public void Activate( string pointName, PlayerController player )
	{
		if ( pointName == "info" ) { VotvShared.ShowToast( InfoText ); return; }
		// Holding a gas can at the valve fills it from the burner's gas (the pak pours into a can under the nozzle).
		if ( pointName == "gasValve" && VotvShared.HeldItemKind?.Invoke() == VotvItemKind.GasCan )
		{
			VotvShared.ShowToast( GasAmount > 0 ? $"Filling the gas can: {MathF.Min( GasAmount, 100 ):0.0} gas" : "No gas in the burner. Burn something first." );
			if ( GasAmount > 0 ) RequestUse( "fillHeld" );
			return;
		}
		if ( pointName == "handle" && !Burning && Door.IsValid() && !Door.IsClosed ) VotvShared.ShowToast( "The door is open" );
		RequestUse( pointName );
	}

	[Rpc.Host]
	public void RequestUse( string point )
	{
#if VOTV_TRUSTED
		var method = Game.TypeLibrary.GetType<VotvCremator>()?.GetMethod( nameof( RequestUse ) );
		if ( method == null ) { if ( Networking.IsHost ) HostUse( point ); return; }
		var wrapped = new WrappedMethod
		{
			Object = this, MethodIdentity = method.Identity, MethodName = nameof( RequestUse ), TypeName = typeof( VotvCremator ).FullName,
			Attributes = new Attribute[] { new Rpc.HostAttribute() }, Resume = () => HostUse( point )
		};
		__rpc_Wrapper( in wrapped, point );
#else
		HostUse( point );
#endif
	}

	void HostUse( string point )
	{
		if ( !Networking.IsHost || !VotvRpcGuard.CallerNear( Scene, WorldPosition, 400 ) ) return;
		switch ( point )
		{
			case "gasValve":
				Pouring = !Pouring;
				break;
			case "fillHeld":
				// shortcut: a held can's own fuel isn't tracked, so this only drains the burner by one can (maxFuel 100).
				GasAmount = MathF.Max( 0, GasAmount - 100 );
				VotvAudio.PlayNetworked( PourLoop, Nozzle, 0.2f, 2f );
				break;
			case "handle" when !_lever:
				// useLever: the handle swings down; if active it swings back up and switches off
				VotvAudio.PlayNetworked( HandleSound, Handle.IsValid() ? Handle.WorldPosition : WorldPosition, 0.25f );
				(_lever, _leverDone) = (true, HandleTime);
				if ( Burning ) { HandleDown = false; return; }
				HandleDown = true;
				break;
		}
	}

	// ---------------------------------------------------------------- simulation

	protected override void OnFixedUpdate()
	{
		if ( !Networking.IsHost ) return;
		HostLever();
		var windup = Math.Clamp( Windup + Time.Delta / WindupTime * (Burning ? 1 : -1), 0, 1 );
		if ( windup != Windup ) Windup = windup;
		if ( Windup <= 0 && Closed && !Burning )
		{
			// setClosed(false) + finishBurning
			Closed = false;
			if ( Door.IsValid() ) Door.Locked = false;
			_health.Clear();
			_fuel.Clear();
		}
		if ( Closed && Windup > 0 ) Burn();
		if ( _nextPour <= 0 )
		{
			_nextPour = PourInterval;
			if ( Pouring && GasAmount > 0 ) GasAmount = MathF.Max( 0, GasAmount - PourRate );
		}
	}

	/// <summary>handleLimeline finished: forward starts a burn (unless the door is open), backward ends it.</summary>
	void HostLever()
	{
		if ( !_lever || _leverDone > 0 ) return;
		_lever = false;
		if ( !HandleDown ) { Burning = false; return; }
		if ( Door.IsValid() && !Door.IsClosed )
		{
			// "The door is open": rewindHandle
			HandleDown = false;
			VotvAudio.PlayNetworked( HandleSound, Handle.IsValid() ? Handle.WorldPosition : WorldPosition, 0.25f );
			return;
		}
		Closed = true;
		Burning = true;
		_nextCollect = 0;
		if ( Door.IsValid() ) { Door.Open = false; Door.Locked = true; }
	}

	/// <summary>collectObjects every second (igniteInside), then every tick each burns by dt·windup.</summary>
	void Burn()
	{
		if ( _nextCollect <= 0 )
		{
			_nextCollect = 1;
			foreach ( var go in Inside() )
				if ( !_health.ContainsKey( go ) )
				{
					var health = VolumeCm3( go ) / 100 + 1;
					_health[go] = health;
					_fuel[go] = health * FuelMult * 0.5f;
				}
		}
		foreach ( var go in _health.Keys.ToList() )
		{
			if ( !go.IsValid() || !go.Active ) { _health.Remove( go ); _fuel.Remove( go ); continue; }
			var left = _health[go] - Time.Delta * Windup;
			if ( left > 0 ) { _health[go] = left; continue; }
			GasAmount += _fuel[go];
			_health.Remove( go );
			_fuel.Remove( go );
			Incinerate( go );
		}
	}

	IEnumerable<GameObject> Inside()
	{
		var half = ChamberExtents;
		var box = BBox.FromPositionAndSize( Vector3.Zero, half * 2 ).Transform( Chamber );
		return Scene.FindInPhysics( box ).Select( go => go.GetComponentInParent<Rigidbody>()?.GameObject ?? go.GetComponentInParent<VotvGarbagePile>()?.GameObject )
			.Where( go => go.IsValid() && go != GameObject && !go.Tags.Has( "votv-hinge-door" ) && go.GetComponentInParent<PlayerController>() is null
				&& go.GetComponentInParent<VotvCremator>() is null && Within( Chamber.PointToLocal( go.WorldPosition ), half ) )
			.Distinct();
	}

	static bool Within( Vector3 p, Vector3 half ) => MathF.Abs( p.x ) <= half.x && MathF.Abs( p.y ) <= half.y && MathF.Abs( p.z ) <= half.z;

	/// <summary>Model bounds volume in cm³ (lib "Get Volume" stand-in); 10000 when there's no model, as addObject's default.</summary>
	static float VolumeCm3( GameObject go )
	{
		var model = go.Components.Get<ModelRenderer>( FindMode.EverythingInSelfAndDescendants )?.Model;
		if ( model is null || model.IsError ) return 10000;
		var size = model.Bounds.Size * go.WorldScale / UnrealSpace.Scale;
		return MathF.Max( MathF.Abs( size.x * size.y * size.z ), 1 );
	}

	/// <summary>
	/// K2_DestroyActor: gone for everyone through the world sync when there is one (networked props die with the host's
	/// destroy, scenery each machine removes), else destroyed. Merely hiding left burnt props piling up disabled, and
	/// any later SetHidden( false ) could bring them back.
	/// </summary>
	void Incinerate( GameObject go )
	{
		if ( VotvWorldSync.Find( Scene ) is { } sync ) sync.Smashed( go.Id );
		else go.Destroy();
	}

	// ---------------------------------------------------------------- presentation (every machine, from synced state)

	protected override void OnUpdate()
	{
		if ( !_started ) return;
		_handle = _handle.Approach( HandleDown ? 1 : 0, Time.Delta / HandleTime );
		// K2_SetRelativeRotation(pitch lerp(0, 90, a)); UE pitch up is s&box pitch down
		if ( Handle.IsValid() ) Handle.WorldRotation = _handleRest * new Angles( -90 * _handle, 0, 0 ).ToRotation();

		if ( Fire.IsValid() )
		{
			// The GameObject, not the Light: VotvLightCuller owns Light.Enabled
			Fire.GameObject.Enabled = Windup > 0;
			Fire.LightColor = FireColor * MathF.Min( 1, MathF.Pow( Windup, 3 ) * FireGain );
		}

		if ( Closed && _burn is null ) _burn = VotvAudio.Loop( BurnLoop, BurnSoundPosition, 0.5f, 1200 );
		else if ( !Closed && _burn is not null ) { _burn.Stop(); _burn = null; }
		VotvAudio.SetLoopVolume( _burn, MathF.Min( 0.5f + 2.5f * Windup, 2 ) );

		var pouring = Pouring && GasAmount > 0;
		if ( pouring && _pour is null ) { _pour = VotvAudio.Loop( PourLoop, Nozzle, 0.2f, 700 ); if ( _pour is not null ) _pour.Pitch = 2; }
		else if ( !pouring && _pour is not null ) { _pour.Stop(); _pour = null; }
	}

	protected override void OnDisabled()
	{
		_burn?.Stop();
		_pour?.Stop();
		_burn = _pour = null;
	}
}
