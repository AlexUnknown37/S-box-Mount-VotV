using System;
using System.Collections.Generic;

namespace Votv;

#if VOTV_TRUSTED
// The standalone DLL build doesn't run s&box's source generator, so tick subscription is declared by hand.
public sealed partial class VotvNpcSync : Sandbox.Internal.IUpdateSubscriber { }
#endif

/// <summary>
/// Host-authoritative VotV entities, the same for every player.
/// Forest entities: a deer, and the den's night antibreather (<see cref="VotvAntibreatherDen"/>), spawned by the host as
/// networked objects that roam and flee players.
/// Everything here is tagged <see cref="NpcTag"/> for the radar.
/// </summary>
[Title( "VotV NPC Sync" ), Category( "Voices of the Void" ), Icon( "accessibility_new" )]
public sealed partial class VotvNpcSync : Component
{
	public const string NpcTag = "votv-npc", CritterTag = "votv-critter";
	sealed class Critter
	{
		public GameObject Go;
		public Vector3 Home, Goal;
		public float Roam, Walk, Run, FleeRange;
		public string Growl;
		public bool Fleeing, Resting;
		public TimeUntil Idle;
	}

	TimeUntil _critterSpawn = 6;
	bool _crittersSpawned;
	readonly List<Critter> _critters = new();

	protected override void OnUpdate()
	{
		if ( !Networking.IsHost ) return;
		if ( !_crittersSpawned && _critterSpawn <= 0 ) SpawnCritters();
		_critters.RemoveAll( c => !c.Go.IsValid() );
		if ( _critters.Count > 0 )
		{
			var players = Players();
			foreach ( var critter in _critters ) MoveCritter( critter, players );
		}
	}

	List<PlayerController> Players() => Scene.GetAllComponents<PlayerController>().Where( p => p.IsValid() && p.Active ).ToList();

	// ---------------------------------------------------------------- forest entities

	void SpawnCritters()
	{
		_crittersSpawned = true;
		// The forest only exists on the base map; the den's antibreather may already be out.
		if ( !Scene.GetAllComponents<VotvReceiver>().Any() || Scene.GetAllObjects( true ).Any( o => o.Tags.Has( CritterTag ) && o.Name == "VotV Deer" ) ) return;
		var center = VotvEventDirector.BaseCenter( Scene );
		if ( ForestPoint( center, 2600, 3600 ) is { } forest )
			Spawn( "VotV Deer", new[] { "mount://votv/meshes/deer/deer.vmdl" }, new Vector3( 60, 18, 50 ), new Color( .35f, .24f, .15f ), forest,
				roam: 1500, walk: 50, run: 320, flee: 480, growl: null,
				skinnedMesh: "/Game/meshes/deer/sk/deerSk", idleAnim: "/Game/meshes/deer/sk/deerSk_Anim_idle",
				walkAnim: "/Game/meshes/deer/sk/deerSk_Anim_walking", runAnim: null, yawOffset: 90f );
	}

	/// <summary>
	/// The antibreather stand-in (statue mesh, skinned walk cycle, roaming and fleeing), spawned and despawned only by
	/// <see cref="VotvAntibreatherDen"/> at night (docs/antibreather-den.md).
	/// </summary>
	// shortcut: a roaming stand-in, not antibreather_C's AI (objects~antibreather.kismet.txt), port that for the real encounter.
	internal GameObject SpawnAntibreather( Vector3 at ) =>
		Spawn( "VotV Antibreather", new[] { "mount://votv/meshes/antibreather/antibreather_LOW_statue_Cube_001.vmdl" }, new Vector3( 16, 16, 88 ),
			new Color( .04f, .04f, .05f ), at, roam: 900, walk: 40, run: 220, flee: 360,
			growl: "/Game/audio/effects/antibreather_gr_",
			skinnedMesh: "/Game/meshes/antibreather/antibreather_LOW_test", idleAnim: "/Game/meshes/antibreather/anim/antibreather_anim1_idle",
			walkAnim: "/Game/meshes/antibreather/anim/antibreather_anim1_walk", runAnim: "/Game/meshes/antibreather/anim/antibreather_anim1_run", yawOffset: 90f );

	/// <summary>Open ground (sky above, not steep) somewhere <paramref name="min"/>–<paramref name="max"/> from a point, or null.</summary>
	Vector3? ForestPoint( Vector3 around, float min, float max )
	{
		for ( var attempt = 0; attempt < 12; attempt++ )
		{
			var at = around + Rotation.FromYaw( Game.Random.Float( 0, 360 ) ).Forward * Game.Random.Float( min, max );
			var ground = Scene.Trace.Ray( at.WithZ( around.z + 4000 ), at.WithZ( around.z - 6000 ) ).WithoutTags( "player" ).Run();
			if ( !ground.Hit || ground.Normal.z < .7f || ground.HasTag( "water" ) ) continue;
			var sky = Scene.Trace.Ray( ground.HitPosition + Vector3.Up * 100, ground.HitPosition + Vector3.Up * 4000 ).Run();
			if ( !sky.Hit ) return ground.HitPosition;
		}
		return null;
	}

	GameObject Spawn( string name, string[] meshes, Vector3 size, Color tint, Vector3 at, float roam, float walk, float run, float flee, string growl,
		string skinnedMesh = null, string idleAnim = null, string walkAnim = null, string runAnim = null, float yawOffset = 0f )
	{
		var go = new GameObject( false, name ) { NetworkMode = NetworkMode.Object };
		go.Tags.Add( NpcTag );
		go.Tags.Add( CritterTag );
		go.WorldPosition = at;
		go.WorldRotation = Rotation.FromYaw( Game.Random.Float( 0, 360 ) );
		// The mesh is a child, so scaling it never scales the networked root.
		var body = new GameObject( go, true, "Body" );
		if ( !string.IsNullOrEmpty( skinnedMesh ) && !string.IsNullOrEmpty( idleAnim ) )
		{
			body.LocalRotation = Rotation.FromYaw( yawOffset );
			var animator = body.AddComponent<VotvAnimator>();
			animator.MeshPath = skinnedMesh;
			animator.AnimPath = idleAnim;
			animator.Loop = true;
			var driver = body.AddComponent<VotvCritterAnim>();
			driver.IdleAnim = idleAnim;
			driver.WalkAnim = walkAnim ?? idleAnim;
			driver.RunAnim = runAnim;
		}
		else
		{
			var renderer = body.AddComponent<ModelRenderer>();
			var model = meshes.Select( m => Model.Load( m ) ).FirstOrDefault( m => m is { IsError: false } );
			if ( model is null )
			{
				// A dark silhouette when the pak mesh isn't there.
				model = Model.Load( "models/dev/box.vmdl" );
				var bounds = Vector3.Max( model.Bounds.Size, Vector3.One );
				body.LocalScale = new Vector3( size.x / bounds.x, size.y / bounds.y, size.z / bounds.z );
				body.LocalPosition = Vector3.Up * (size.z / 2 - model.Bounds.Center.z * body.LocalScale.z);
				renderer.Tint = tint;
			}
			else
			{
				// Keep the pak's size unless it's absurd for a creature, then fit it to the expected height.
				var height = MathF.Max( 1, model.Bounds.Size.z );
				var scale = height is < 20 or > 250 ? size.z / height : 1;
				body.LocalScale = scale;
				body.LocalPosition = Vector3.Up * (-model.Bounds.Mins.z * scale);
			}
			renderer.Model = model;
		}
		go.Enabled = true;
		go.NetworkSpawn();
		_critters.Add( new Critter { Go = go, Home = at, Goal = at, Roam = roam, Walk = walk, Run = run, FleeRange = flee, Growl = growl } );
		return go;
	}

	void NewGoal( Critter c ) => c.Goal = c.Home + Rotation.FromYaw( Game.Random.Float( 0, 360 ) ).Forward * Game.Random.Float( 0, c.Roam );

	void MoveCritter( Critter c, List<PlayerController> players )
	{
		if ( !c.Go.IsValid() ) return;
		var position = c.Go.WorldPosition;
		var nearest = players.OrderBy( p => p.WorldPosition.Distance( position ) ).FirstOrDefault();
		var near = nearest.IsValid() ? (nearest.WorldPosition - position).WithZ( 0 ).Length : float.MaxValue;
		// Nobody around: stand still and save the traces.
		if ( near > 15000 ) return;

		if ( near < c.FleeRange )
		{
			if ( !c.Fleeing && c.Growl != null ) VotvAudio.PlayNetworked( c.Growl + Game.Random.Int( 1, 3 ), position + Vector3.Up * 60, 1, 1, 2500 );
			c.Fleeing = true;
			c.Resting = false;
			var away = (position - nearest.WorldPosition).WithZ( 0 );
			var goal = position + (away.Length > 1 ? away.Normal : Vector3.Forward) * 900;
			// Leashed to its patch of forest.
			var leash = goal - c.Home;
			c.Goal = leash.Length > c.Roam * 2 ? c.Home + leash.Normal * c.Roam * 2 : goal;
		}
		else if ( c.Fleeing && near > c.FleeRange * 1.6f ) c.Fleeing = false;

		var flat = (c.Goal - position).WithZ( 0 );
		if ( flat.Length < 40 )
		{
			if ( c.Fleeing ) { NewGoal( c ); return; }
			if ( !c.Resting ) { c.Resting = true; c.Idle = Game.Random.Float( 2, 6 ); }
			if ( c.Idle > 0 ) return;
			c.Resting = false;
			NewGoal( c );
			return;
		}
		var direction = flat.Normal;
		var next = position + direction * MathF.Min( (c.Fleeing ? c.Run : c.Walk) * Time.Delta, flat.Length );
		var blocked = Scene.Trace.Ray( position + Vector3.Up * 30, next + Vector3.Up * 30 + direction * 20 )
			.IgnoreGameObjectHierarchy( c.Go ).WithoutTags( "player", NpcTag ).Run();
		var ground = Scene.Trace.Ray( next + Vector3.Up * 80, next + Vector3.Down * 300 ).IgnoreGameObjectHierarchy( c.Go ).WithoutTags( "player", NpcTag ).Run();
		if ( blocked.Hit || !ground.Hit || ground.Normal.z < .55f || ground.HasTag( "water" ) ) { NewGoal( c ); return; }
		c.Go.WorldPosition = ground.HitPosition;
		c.Go.WorldRotation = Rotation.Lerp( c.Go.WorldRotation, Rotation.FromYaw( Rotation.LookAt( direction ).Yaw() ), Time.Delta * 5 );
	}

	protected override void OnDestroy()
	{
		// The host's critters go with the systems object.
		foreach ( var c in _critters )
			if ( c.Go.IsValid() ) c.Go.Destroy();
		_critters.Clear();
	}
}

#if VOTV_TRUSTED
public sealed partial class VotvCritterAnim : Sandbox.Internal.IUpdateSubscriber { }
#endif

/// <summary>Switches a critter's <see cref="VotvAnimator"/> between idle, walk, and run clips from observed ground speed on every client.</summary>
public sealed partial class VotvCritterAnim : Component
{
	[Property] public string IdleAnim { get; set; }
	[Property] public string WalkAnim { get; set; }
	[Property] public string RunAnim { get; set; }

	Vector3 _lastPos;
	bool _init;
	float _smoothSpeed;
	string _active;

	protected override void OnUpdate()
	{
		var animator = GetComponent<VotvAnimator>();
		if ( !animator.IsValid() ) return;
		var pos = GameObject.Parent.IsValid() ? GameObject.Parent.WorldPosition : WorldPosition;
		if ( !_init )
		{
			_lastPos = pos;
			_init = true;
			return;
		}
		var dt = MathF.Max( Time.Delta, 0.001f );
		var instSpeed = (pos - _lastPos).WithZ( 0 ).Length / dt;
		_lastPos = pos;
		_smoothSpeed = _smoothSpeed.LerpTo( instSpeed, MathF.Min( 1f, dt * 8f ) );

		string clip;
		float rate;
		if ( _smoothSpeed < 12f )
		{
			clip = IdleAnim;
			rate = 1f;
		}
		else if ( _smoothSpeed < 140f || string.IsNullOrEmpty( RunAnim ) )
		{
			clip = WalkAnim ?? IdleAnim;
			rate = Math.Clamp( _smoothSpeed / 55f, 0.7f, 2.4f );
		}
		else
		{
			clip = RunAnim;
			rate = Math.Clamp( _smoothSpeed / 190f, 0.9f, 1.8f );
		}

		if ( !string.IsNullOrEmpty( clip ) && clip != _active )
		{
			_active = clip;
			animator.Play( clip, true, rate );
		}
		else
		{
			animator.PlaybackRate = rate;
		}
	}
}
