using System;

namespace Votv;

#if VOTV_TRUSTED
public sealed partial class VotvMicrowave : Sandbox.Internal.IUpdateSubscriber, Sandbox.Internal.IFixedUpdateSubscriber { }
#endif

/// <summary>
/// VotV's prop_microwave_C, from ExecuteUbergraph_prop_microwave. Its "Box" offers action 4 (cycle @timer through
/// 5/10/15/30/60 s) and action 8 (wave: refused while the door is open, else @active, PointLight on, microwave_loop
/// playing, @time = @timer). While active @time runs down (after 0.5 s), the plate turns 60°/s, and metal things inside
/// (physical material metal/device/battery/doohickey) spark (sparkLong_Cue, 10% per tick) and get flung spinning
/// (1000°/s); at 0 it dings (microwave_ding) and stops. The prompt reads "Activate to start"/"Active" over
/// "Timer: n"/"Time: n".
/// </summary>
/// <remarks>
/// One prompt per box here: with the door shut use starts it, with the door open (when VotV won't start) use cycles
/// the timer. Power comes through its <see cref="VotvPowerCord"/>: unplugged (or the breaker / a transformer off) the
/// light and loop go out and the countdown pauses, picking up again when power returns (cordUnplugged keeps @active).
/// Food inside warms up and, once warm, counts as cooked: raw potato, fish and shrimp become their cooked rows.
/// shortcut: heat doesn't drift back to room temperature (VotV's @temperature does); cool it if warm-forever matters.
/// </remarks>
[Title( "VotV Microwave" ), Category( "Voices of the Void" ), Icon( "microwave" )]
public sealed partial class VotvMicrowave : Component, IVotvActivatable
{
	static readonly float[] Timers = { 5, 10, 15, 30, 60 };
	/// <summary>Kelvin per second and the most it reaches (under the 348 K that burns), and the warmth that cooks.</summary>
	const float HeatRate = 12, MaxHeat = 345, CookedAt = 303, SyncEvery = .5f;
	const string Loop = "/Game/audio/effects/microwave_loop", Ding = "/Game/audio/effects/microwave_ding";
	/// <summary>Stand-ins for the pak's physical materials (metal, device, battery, doohickey), by prop name.</summary>
	static readonly string[] MetalWords = { "metal", "battery", "doohickey", "device", "gascan", "wrench", "screw", "knife", "fork", "spoon", "pipe", "drive", "can_" };

	[Property] public VotvHingeDoor Door { get; set; }
	[Property] public GameObject Plate { get; set; }
	[Property] public PointLight Light { get; set; }
	/// <summary>The "Box" (local to this object): what's inside it gets microwaved.</summary>
	[Property] public Transform Box { get; set; }
	[Property] public Vector3 BoxExtents { get; set; }
	/// <summary>A store-bought copy: its door is hung by the host after the body is spawned, and goes with it (VotvMap.HangBoughtDoor).</summary>
	[Property] public bool Bought { get; set; }

#pragma warning disable CS0618 // This DLL has no generated Sync setter; Query polling lets the engine observe changes.
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public bool Running { get; set; }
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public int TimerMode { get; set; }
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public float TimeLeft { get; set; }
#pragma warning restore CS0618

	float Timer => Timers[Math.Clamp( TimerMode, 0, Timers.Length - 1 )];
	// A bought copy's door is spawned by the host, so a client finds it by its frame.
	VotvHingeDoor Hinge => Door.IsValid() || !Bought ? Door : Door = Scene.GetAllComponents<VotvHingeDoor>().FirstOrDefault( d => d.Frame == GameObject );
	bool DoorOpen => Hinge.IsValid() && !Hinge.IsClosed;
	/// <summary>Live through its cord; one without a cord (none could be made) keeps working as before.</summary>
	public bool Powered => Cord is not { } cord || cord.IsPowered;
	VotvPowerCord Cord => _cord.IsValid() ? _cord : _cord = VotvPowerCord.ForAppliance( GameObject );

	TimeSince _since, _sinceSync;
	bool _shown;
	SoundHandle _loop;
	VotvPowerCord _cord;

	/// <summary>prop_microwave's cord: local (40, -27, 15) cm, cordMaxLength 300.</summary>
	static readonly Vector3 CordAnchor = new( 40, 27, 15 );

	public string ActivationLabel( string pointName ) => (Powered ? "" : "No power · ") + (Running ? $"Active · Time: {TimeLeft:0.0}"
		: DoorOpen ? $"Timer: {Timer:0} (shut the door to start)" : $"Activate to start · Timer: {Timer:0}");

	public bool CanActivate( string pointName ) => true;

	public void Activate( string pointName, PlayerController player )
	{
		// Activate only works while powered (the timer still cycles with the door open).
		if ( !Running && !DoorOpen && !Powered ) { VotvShared.ShowToast( "Microwave has no power — plug its cord into a wall outlet!" ); return; }
		RequestUse();
	}

	protected override void OnStart()
	{
		// BuildMicrowave's mass is set before the map's colliders exist, and they recompute it; set it again on the live body.
		if ( GetComponent<Rigidbody>() is { MassOverride: > 0 } body )
		{
			var mass = body.MassOverride;
			body.MassOverride = 0;
			body.MassOverride = mass;
		}
		if ( Bought && Networking.IsHost && !Door.IsValid() ) Door = VotvMap.HangBoughtDoor( GameObject );
		// The map's cord_C (VotvMap.BuildCords) normally exists; a microwave without one gets its own, unplugged like VotV.
		if ( Networking.IsHost && Cord is null ) VotvPowerCord.Attach( GameObject, CordAnchor * UnrealSpace.Scale, 300 * UnrealSpace.Scale );
	}

	[Rpc.Host]
	public void RequestUse()
	{
#if VOTV_TRUSTED
		var method = Game.TypeLibrary.GetType<VotvMicrowave>()?.GetMethod( nameof( RequestUse ) );
		if ( method == null ) { if ( Networking.IsHost ) HostUse(); return; }
		var wrapped = new WrappedMethod
		{
			Object = this, MethodIdentity = method.Identity, MethodName = nameof( RequestUse ), TypeName = typeof( VotvMicrowave ).FullName,
			Attributes = new Attribute[] { new Rpc.HostAttribute() }, Resume = HostUse
		};
		__rpc_Wrapper( in wrapped );
#else
		HostUse();
#endif
	}

	void HostUse()
	{
		if ( !Networking.IsHost || Running || !VotvRpcGuard.CallerNear( Scene, WorldPosition, 250 ) ) return;
		if ( DoorOpen ) { TimerMode = (TimerMode + 1) % Timers.Length; return; }
		if ( !Powered ) return;
		Running = true;
		TimeLeft = Timer;
		_since = 0;
	}

	protected override void OnFixedUpdate()
	{
		if ( !Networking.IsHost || !Running ) return;
		if ( _since < 0.5f && !DoorOpen ) return;
		TimeLeft = MathF.Max( 0, TimeLeft - Time.Delta );
		// Opening the door mid-cycle ends it with the ding too (doorOpened: if active, goto the time-up branch).
		if ( TimeLeft <= 0 || DoorOpen )
		{
			Running = false;
			// The last half second of heat hasn't been sent yet.
			var sync = VotvWorldSync.Find( Scene );
			foreach ( var food in FoodInside() ) sync?.SyncFood( food );
			VotvAudio.PlayNetworked( Ding, WorldTransform.PointToWorld( Box.Position ) );
			return;
		}
		if ( !Powered ) { _since = 0; return; } // paused: no countdown, no sparks; the 0.5 s lead-in again on replug
		Heat();
		foreach ( var body in Inside() )
		{
			if ( Random.Shared.Float( 0, 1 ) > 0.1f ) continue;
			VotvAudio.PlayNetworked( "/Game/audio/effects/sparkLong-0" + Random.Shared.Next( 1, 5 ), body.WorldPosition );
			body.AngularVelocity = Vector3.Random.Normal * 1000f.DegreeToRadian();
		}
	}

	void Heat()
	{
		var sync = VotvWorldSync.Find( Scene );
		var send = _sinceSync >= SyncEvery;
		if ( send ) _sinceSync = 0;
		foreach ( var food in FoodInside() )
		{
			food.Temperature = MathF.Max( food.Temperature, MathF.Min( MaxHeat, food.Temperature + HeatRate * Time.Delta ) );
			var cooks = !food.Cooked && food.Temperature > CookedAt;
			if ( cooks )
			{
				food.Cooked = true;
				if ( CookedRow( food ) is { } row )
				{
					VotvWorldSync.Become( food, row );
					if ( food.UsesLeft > 0 ) food.UsesLeft = Math.Min( food.UsesLeft, VotvSurvival.BitesFor( row, food.DisplayName ) );
				}
			}
			if ( send || cooks ) sync?.SyncFood( food );
		}
	}

	/// <summary>The list_props row raw food cooks into, or null.</summary>
	static string CookedRow( VotvPropMeta meta )
	{
		// A prop placed without a row name is known by its Blueprint.
		var id = !string.IsNullOrEmpty( meta.PropId ) ? meta.PropId
			: VotvPropCatalog.Catalog?.Props.Values.FirstOrDefault( p => p.Class == meta.ActorClass )?.Id;
		return id switch
		{
			"potato" => "potato_c",
			"potato_h" => "potato_hc",
			"potato_q" => "potato_qc",
			"shrimp_r" or "shrimpa_r" => "shrimpa_c",
			_ when id?.StartsWith( "fishsteak_" ) == true => "fishsteakC_" + id["fishsteak_".Length..],
			_ => null
		};
	}

	/// <summary>
	/// The food in the chamber, whoever simulates it (its temperature is the host's), once each.
	/// </summary>
	IEnumerable<VotvPropMeta> FoodInside()
		=> Scene.FindInPhysics( Chamber() ).Select( go => go.Components.Get<VotvPropMeta>( FindMode.EverythingInSelfAndAncestors ) )
			.Where( m => m.IsValid() && m.GameObject != GameObject
				&& (VotvSurvival.Edible( m.Kind, m.PropId, m.ActorClass ) || CookedRow( m ) != null) )
			.Distinct().ToList();

	BBox Chamber() => BBox.FromPositionAndSize( Vector3.Zero, BoxExtents * 2 ).Transform( WorldTransform.ToWorld( Box ) );

	IEnumerable<Rigidbody> Inside()
	{
		return Scene.FindInPhysics( Chamber() ).Select( go => go.GetComponent<Rigidbody>() )
			.Where( b => b.IsValid() && !b.IsProxy && b.GameObject != GameObject && !b.GameObject.Tags.Has( "votv-hinge-door" ) && Metal( b.GameObject ) );
	}

	static bool Metal( GameObject go )
	{
		var meta = go.GetComponent<VotvPropMeta>();
		var name = $"{meta?.PropId} {meta?.ActorClass} {go.Name}";
		return MetalWords.Any( w => name.Contains( w, StringComparison.OrdinalIgnoreCase ) );
	}

	protected override void OnUpdate()
	{
		var on = Running && Powered;
		if ( on && Plate.IsValid() ) Plate.LocalRotation *= Rotation.FromYaw( -60 * Time.Delta ); // UE yaw +60°/s
		if ( _loop is not null ) _loop.Position = WorldTransform.PointToWorld( Box.Position );
		if ( _shown == on ) return;
		_shown = on;
		if ( Light.IsValid() ) Light.GameObject.Enabled = on; // VotvLightCuller owns Light.Enabled
		_loop?.Stop();
		_loop = on ? VotvAudio.Loop( Loop, WorldTransform.PointToWorld( Box.Position ), 0.5f ) : null;
	}

	protected override void OnDestroy()
	{
		if ( Bought && Networking.IsHost && Door.IsValid() ) Door.GameObject.Destroy();
	}

	protected override void OnDisabled()
	{
		_loop?.Stop();
		_loop = null;
		_shown = false;
	}
}
