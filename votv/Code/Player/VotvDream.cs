using System;
using System.Collections.Generic;
using Sandbox.UI;
using Sandbox.UI.Construct;

namespace Votv;

/// <summary>
/// VotV's playable nightmare/dream sequences (dreamBase_C + dream_dreambase, dream_run, dream_mann, dream_fill).
/// Runs purely locally in a private pocket far above the map (Z = +45,000 in) so co-op partners are never disturbed.
/// Uses real pak meshes (/Game/meshes/dreambase/dreambase, cubb, doorFrame/door_L/door_R, mann_s_1),
/// real pak materials (inst_triplanar_tileFLoor0001, inst_mannDr_sk, mat_dreamwall, mat_dreamFill),
/// and real pak audio (ambience_dream, dreamscream-01..10).
/// </summary>
sealed class VotvDream( VotvPlayerSystem system )
{
	static readonly Vector3 PocketOrigin = new( 0f, 0f, 45000f );

	public enum DreamKind { Base, Run, Mannequins, Fill }

	public bool Active { get; private set; }
	public DreamKind Kind { get; private set; }
	public float TimeRemaining { get; private set; }
	public string Prompt { get; private set; } = "";

	Scene Scene => system.Scene;
	PlayerController Player => system.Player;
	VotvMount Mount => Sandbox.Mounting.Directory.Get( "votv" ) as VotvMount;

	GameObject arena, hudGo;
	Panel blurOverlay, flashOverlay;
	Label bannerTitle, bannerSub;
	SoundHandle dreamLoop, extraLoop;

	Vector3 savedPos;
	Angles savedAngles;
	Color savedBg;
	CameraComponent savedCam;
	Rotation laggedRot;
	bool hasLagRot;

	// Per-dream entities
	GameObject stalker, wallGo, waterGo;
	Vector3 exitGoal;
	float exitRadius = 60f;
	float waterZ, dreamElapsed;
	TimeUntil nextScream;
	readonly List<GameObject> mannequins = new();

	// Wake-up flash & blur fade
	float wakeFlash;
	Color wakeFlashColor = new( .85f, .05f, .05f );

	Model LoadPakModel( string path ) =>
		Mount?.MountUrl( path, ".vmdl" ) is { } url && Model.Load( url ) is { IsError: false } m ? m : null;

	Material LoadPakMaterial( string path ) =>
		Mount?.MountUrl( path, ".vmat" ) is { } url && Material.Load( url ) is { IsError: false } m ? m : null;

	public void StartRandom()
	{
		var values = new[] { DreamKind.Base, DreamKind.Run, DreamKind.Mannequins, DreamKind.Fill };
		Start( values[Random.Shared.Next( values.Length )] );
	}

	public bool Start( DreamKind kind )
	{
		if ( Active || !Player.IsValid() || !Scene.IsValid() ) return false;

		Active = true;
		Kind = kind;
		dreamElapsed = 0f;
		mannequins.Clear();
		stalker = wallGo = waterGo = null;
		exitGoal = Vector3.Zero;
		exitRadius = 60f;

		// Remember bed/world pose so waking puts the player right back where they fell asleep.
		savedPos = Player.WorldPosition;
		savedAngles = Player.EyeAngles;
		savedCam = Scene.Camera;
		if ( savedCam.IsValid() )
		{
			savedBg = savedCam.BackgroundColor;
			savedCam.BackgroundColor = Color.Black;
		}
		hasLagRot = false;

		system.Interact.Reset();
		system.Tools.Unequip();
		system.CloseModal();
		VotvDayNight.LocalDream = true;

		arena = new GameObject( true, $"VotV Dream ({kind})" ) { NetworkMode = NetworkMode.Never, WorldPosition = PocketOrigin };

		Vector3 spawn;
		Angles spawnAngles = new( 0, 0, 0 );
		switch ( kind )
		{
			case DreamKind.Base:
				(spawn, spawnAngles) = BuildDreamBase();
				TimeRemaining = 45f;
				Prompt = "Survive the nightmare...";
				break;
			case DreamKind.Run:
				(spawn, spawnAngles) = BuildDreamRun();
				TimeRemaining = 45f;
				Prompt = "RUN! Reach the doorway!";
				break;
			case DreamKind.Mannequins:
				(spawn, spawnAngles) = BuildDreamMannequins();
				TimeRemaining = 40f;
				Prompt = "Don't look away...";
				break;
			default:
				(spawn, spawnAngles) = BuildDreamFill();
				TimeRemaining = 50f;
				Prompt = "Climb! Don't let the dark water take you!";
				break;
		}

		// Subtle personal dim dream visibility light so silhouettes remain readable in the dark.
		var aura = new GameObject( arena, true, "Dream aura" ) { NetworkMode = NetworkMode.Never, WorldPosition = spawn + Vector3.Up * 56f };
		var pl = aura.AddComponent<PointLight>();
		pl.LightColor = new Color( .42f, .44f, .52f ) * .9f;
		pl.Radius = 460f;
		pl.Attenuation = 1.6f;
		pl.Shadows = false;

		TeleportPlayer( spawn, spawnAngles );
		dreamLoop = VotvAudio.Loop( "/Game/audio/ambience/ambience_dream", spawn, .55f, 100000, channel: VotvAudio.Channel.Ambience );
		nextScream = Random.Shared.Float( 5f, 11f );
		EnsureHud();
		return true;
	}

	void TeleportPlayer( Vector3 pos, Angles angles )
	{
		if ( !Player.IsValid() ) return;
		Player.WorldPosition = pos;
		Player.EyeAngles = angles;
		Player.Transform.ClearInterpolation();
		if ( Player.Body.IsValid() ) Player.Body.Velocity = Vector3.Zero;
	}

	// ---------------------------------------------------------------- Arena builders (real VotV pak assets)

	GameObject AddBlock( string name, Vector3 localPos, Vector3 sizeInches, Material mat, bool collider = true, Color? tint = null )
	{
		var go = new GameObject( arena, true, name ) { NetworkMode = NetworkMode.Never, LocalPosition = localPos };
		var model = LoadPakModel( "/Game/meshes/misc/cubb" ) ?? Model.Load( "models/dev/box.vmdl" );
		var baseSize = model.Bounds.Size;
		var scale = new Vector3(
			sizeInches.x / MathF.Max( baseSize.x, .1f ),
			sizeInches.y / MathF.Max( baseSize.y, .1f ),
			sizeInches.z / MathF.Max( baseSize.z, .1f ) );
		// Center the mesh under a unit-scale parent so LocalPosition is always the true box center regardless of cubb's pivot.
		var meshGo = new GameObject( go, true, "Mesh" )
		{
			NetworkMode = NetworkMode.Never,
			LocalPosition = -model.Bounds.Center * scale,
			LocalScale = scale
		};
		var mr = meshGo.AddComponent<ModelRenderer>();
		mr.Model = model;
		if ( mat != null ) mr.MaterialOverride = mat;
		if ( tint is { } c ) mr.Tint = c;
		if ( collider )
		{
			var box = go.AddComponent<BoxCollider>();
			box.Center = Vector3.Zero;
			box.Scale = sizeInches;
			box.Static = true;
		}
		return go;
	}

	PointLight AddDreamLight( Vector3 localPos, Color color, float radius, float atten = 1.8f )
	{
		var go = new GameObject( arena, true, "Dream light" ) { NetworkMode = NetworkMode.Never, LocalPosition = localPos };
		var l = go.AddComponent<PointLight>();
		l.LightColor = color;
		l.Radius = radius;
		l.Attenuation = atten;
		l.Shadows = false;
		return l;
	}

	void PlaceExitDoor( Vector3 localPos, float yaw )
	{
		var root = new GameObject( arena, true, "Dream exit" ) { NetworkMode = NetworkMode.Never, LocalPosition = localPos, LocalRotation = Rotation.FromYaw( yaw ) };
		void Part( string path )
		{
			if ( LoadPakModel( path ) is not { } m ) return;
			var g = new GameObject( root, true, path ) { NetworkMode = NetworkMode.Never };
			g.AddComponent<ModelRenderer>().Model = m;
		}
		Part( "/Game/meshes/door/doorFrame" );
		AddDreamLight( localPos + Vector3.Up * 64f, new Color( 1f, .95f, .82f ) * 3.2f, 380f, 1.2f );
		exitGoal = PocketOrigin + localPos + Vector3.Up * 40f;
	}

	GameObject SpawnDreamMannequin( Vector3 localPos, float yaw )
	{
		var go = new GameObject( arena, true, "Dream mannequin" )
		{
			NetworkMode = NetworkMode.Never,
			LocalPosition = localPos,
			LocalRotation = Rotation.FromYaw( yaw )
		};
		var mr = go.AddComponent<ModelRenderer>();
		mr.Model = LoadPakModel( "/Game/meshes/mann/mann_s_1" ) ?? LoadPakModel( "/Game/meshes/misc/cubb" ) ?? Model.Load( "models/dev/box.vmdl" );
		if ( LoadPakMaterial( "/Game/meshes/mann/inst_mannDr_sk" ) is { } m ) mr.MaterialOverride = m;
		else mr.Tint = new Color( .18f, .16f, .18f );
		return go;
	}

	(Vector3 Spawn, Angles Angles) BuildDreamBase()
	{
		var baseModel = LoadPakModel( "/Game/meshes/dreambase/dreambase" );
		if ( baseModel != null )
		{
			// Exact dream_dreambase blueprint offset & scale: RelativeLocation (274, 1303, -455), Scale 0.9.
			var go = new GameObject( arena, true, "DreamBase mesh" )
			{
				NetworkMode = NetworkMode.Never,
				LocalPosition = new Vector3( 274f, -1303f, -455f ) * UnrealSpace.Scale,
				LocalScale = Vector3.One * 0.9f
			};
			go.AddComponent<ModelRenderer>().Model = baseModel;
			var mc = go.AddComponent<ModelCollider>();
			mc.Model = baseModel;
			mc.Static = true;

			// Eerie crimson/cold lighting through the twisted base interior.
			AddDreamLight( new Vector3( 0, 0, 100 ), new Color( .85f, .22f, .18f ) * 1.6f, 650f );
			AddDreamLight( new Vector3( -320, -240, 120 ), new Color( .35f, .42f, .58f ) * 1.4f, 700f );
			AddDreamLight( new Vector3( 220, -420, 120 ), new Color( .8f, .25f, .2f ) * 1.3f, 700f );
			AddDreamLight( new Vector3( -180, 260, 120 ), new Color( .4f, .35f, .5f ) * 1.3f, 700f );

			// Safety catch floor far below in case a gap exists in dreambase collision.
			AddBlock( "SafetyFloor", new Vector3( 0, 0, -240 ), new Vector3( 2400, 2400, 16 ), LoadPakMaterial( "/Game/bingus/inst_triplanar_tileFLoor0001" ), true, new Color( .12f, .1f, .1f ) );

			// Probe downward onto the real dreambase floor near origin.
			var top = PocketOrigin + Vector3.Up * 120f;
			var hit = Scene.Trace.Ray( top, top + Vector3.Down * 400f ).Run();
			var floor = hit.Hit ? hit.HitPosition + Vector3.Up * 4f : PocketOrigin + Vector3.Up * 10f;

			// Stalker mannequin spawns further down the corridor.
			var stalkerStart = new Vector3( -360f, -180f, floor.z - PocketOrigin.z );
			stalker = SpawnDreamMannequin( stalkerStart, 0f );
			return (floor, new Angles( 0, 180, 0 ));
		}
		// Fallback if dreambase mesh failed to load: use Mannequins arena.
		return BuildDreamMannequins();
	}

	(Vector3 Spawn, Angles Angles) BuildDreamRun()
	{
		var tile = LoadPakMaterial( "/Game/bingus/inst_triplanar_tileFLoor0001" );
		var wallMat = LoadPakMaterial( "/Game/materials/basic/mat_dreamwall" );
		const float len = 2400f, width = 180f, height = 160f;
		var darkTint = new Color( .45f, .42f, .45f );

		AddBlock( "Floor", new Vector3( len * .5f, 0, -10 ), new Vector3( len + 200, width + 20, 20 ), tile, true, darkTint );
		AddBlock( "Ceil", new Vector3( len * .5f, 0, height + 10 ), new Vector3( len + 200, width + 20, 20 ), tile, true, darkTint );
		AddBlock( "WallL", new Vector3( len * .5f, width * .5f + 10, height * .5f ), new Vector3( len + 200, 20, height + 20 ), tile, true, darkTint );
		AddBlock( "WallR", new Vector3( len * .5f, -width * .5f - 10, height * .5f ), new Vector3( len + 200, 20, height + 20 ), tile, true, darkTint );
		AddBlock( "EndWall", new Vector3( len + 100, 0, height * .5f ), new Vector3( 20, width + 20, height + 20 ), tile, true, darkTint );

		// Alternating pillars to weave past while sprinting.
		for ( var i = 1; i <= 7; i++ )
		{
			var x = i * 280f;
			var side = (i % 2 == 0 ? 1f : -1f) * 34f;
			AddBlock( $"Pillar{i}", new Vector3( x, side, height * .5f ), new Vector3( 28, 42, height ), tile, true, new Color( .3f, .28f, .3f ) );
			AddDreamLight( new Vector3( x, -side * .5f, height - 24 ), i % 2 == 0 ? new Color( .95f, .32f, .22f ) * 1.4f : new Color( .65f, .72f, .85f ) * 1.1f, 360f );
		}

		// Advancing black nightmare wall behind the player.
		wallGo = AddBlock( "DreamWall", new Vector3( -180f, 0, height * .5f ), new Vector3( 36, width + 10, height + 10 ), wallMat, false, new Color( .04f, .01f, .02f ) );
		var wLight = new GameObject( wallGo, true, "Wall glow" ) { NetworkMode = NetworkMode.Never, LocalPosition = new Vector3( 30, 0, 0 ) }.AddComponent<PointLight>();
		wLight.LightColor = new Color( 1f, .08f, .05f ) * 2.5f;
		wLight.Radius = 380f;
		wLight.Shadows = false;

		PlaceExitDoor( new Vector3( len + 72f, 0, 0 ), 180f );
		exitRadius = 72f;
		return (PocketOrigin + new Vector3( 60f, 0, 4f ), new Angles( 0, 0, 0 ));
	}

	(Vector3 Spawn, Angles Angles) BuildDreamMannequins()
	{
		var tile = LoadPakMaterial( "/Game/bingus/inst_triplanar_tileFLoor0001" );
		const float size = 1500f, wallH = 260f;
		AddBlock( "Floor", new Vector3( 0, 0, -10 ), new Vector3( size, size, 20 ), tile, true, new Color( .42f, .44f, .48f ) );
		AddBlock( "WallN", new Vector3( size * .5f, 0, wallH * .5f ), new Vector3( 20, size, wallH ), tile, true, new Color( .2f, .2f, .24f ) );
		AddBlock( "WallS", new Vector3( -size * .5f, 0, wallH * .5f ), new Vector3( 20, size, wallH ), tile, true, new Color( .2f, .2f, .24f ) );
		AddBlock( "WallE", new Vector3( 0, size * .5f, wallH * .5f ), new Vector3( size, 20, wallH ), tile, true, new Color( .2f, .2f, .24f ) );
		AddBlock( "WallW", new Vector3( 0, -size * .5f, wallH * .5f ), new Vector3( size, 20, wallH ), tile, true, new Color( .2f, .2f, .24f ) );

		// Grid of dream pillars (mirrors dream_mann's pillar0..11 ring).
		float[] coords = { -420f, -180f, 180f, 420f };
		foreach ( var px in coords )
			foreach ( var py in coords )
			{
				if ( MathF.Abs( px ) < 200f && MathF.Abs( py ) < 200f ) continue;
				AddBlock( $"Pillar_{px}_{py}", new Vector3( px, py, 160 ), new Vector3( 46, 46, 320 ), tile, true, new Color( .28f, .28f, .32f ) );
			}

		AddDreamLight( new Vector3( 0, 0, 180 ), new Color( .65f, .7f, .82f ) * 1.4f, 950f );
		AddDreamLight( new Vector3( 420, 420, 160 ), new Color( .85f, .22f, .2f ) * 1.1f, 650f );
		AddDreamLight( new Vector3( -420, -420, 160 ), new Color( .85f, .22f, .2f ) * 1.1f, 650f );

		for ( var i = 0; i < 6; i++ )
		{
			var a = i * (MathF.Tau / 6f);
			var pos = new Vector3( MathF.Cos( a ) * 540f, MathF.Sin( a ) * 540f, 0f );
			mannequins.Add( SpawnDreamMannequin( pos, a * 180f / MathF.PI + 180f ) );
		}
		return (PocketOrigin + Vector3.Up * 4f, new Angles( 0, 0, 0 ));
	}

	(Vector3 Spawn, Angles Angles) BuildDreamFill()
	{
		var tile = LoadPakMaterial( "/Game/bingus/inst_triplanar_tileFLoor0001" );
		var fillMat = LoadPakMaterial( "/Game/materials/basic/mat_dreamFill" );
		const float w = 520f, h = 680f;

		AddBlock( "Floor", new Vector3( 0, 0, -10 ), new Vector3( w + 20, w + 20, 20 ), tile, true, new Color( .36f, .4f, .44f ) );
		AddBlock( "WallN", new Vector3( w * .5f + 10, 0, h * .5f ), new Vector3( 20, w + 20, h ), tile, true, new Color( .26f, .3f, .34f ) );
		AddBlock( "WallS", new Vector3( -w * .5f - 10, 0, h * .5f ), new Vector3( 20, w + 20, h ), tile, true, new Color( .26f, .3f, .34f ) );
		AddBlock( "WallE", new Vector3( 0, w * .5f + 10, h * .5f ), new Vector3( w + 20, 20, h ), tile, true, new Color( .26f, .3f, .34f ) );
		AddBlock( "WallW", new Vector3( 0, -w * .5f - 10, h * .5f ), new Vector3( w + 20, 20, h ), tile, true, new Color( .26f, .3f, .34f ) );

		// Spiral climbing ledges up to the exit doorway (each step ~46 in high: easily jumpable or mantleable).
		var ledges = new (Vector3 Pos, Vector3 Size)[]
		{
			(new( 150, -140, 44 ), new( 120, 120, 16 )),
			(new( 150, 40, 92 ), new( 110, 120, 16 )),
			(new( 110, 175, 140 ), new( 130, 110, 16 )),
			(new( -60, 175, 188 ), new( 130, 110, 16 )),
			(new( -175, 70, 236 ), new( 110, 130, 16 )),
			(new( -175, -110, 284 ), new( 110, 130, 16 )),
			(new( -40, -175, 332 ), new( 130, 110, 16 )),
			(new( 130, -150, 380 ), new( 130, 110, 16 )),
			(new( 155, 20, 428 ), new( 130, 150, 16 )),
			(new( 155, 165, 464 ), new( 150, 140, 18 )),
		};
		for ( var i = 0; i < ledges.Length; i++ )
			AddBlock( $"Ledge{i}", ledges[i].Pos, ledges[i].Size, tile, true, new Color( .48f, .52f, .56f ) );

		AddDreamLight( new Vector3( 0, 0, 180 ), new Color( .45f, .62f, .78f ) * 1.4f, 650f );
		AddDreamLight( new Vector3( 0, 0, 420 ), new Color( .65f, .78f, .92f ) * 1.6f, 650f );

		// Rising dark water plane.
		waterZ = -24f;
		waterGo = AddBlock( "DreamWater", new Vector3( 0, 0, waterZ ), new Vector3( w - 4, w - 4, 8 ), fillMat, false, new Color( .05f, .10f, .16f, .88f ) );
		extraLoop = VotvAudio.Loop( "/Game/audio/effects/waterRiverLoop", PocketOrigin, .35f, 2000, channel: VotvAudio.Channel.Ambience );

		PlaceExitDoor( new Vector3( 190f, 165f, 474f ), 180f );
		exitRadius = 74f;
		return (PocketOrigin + new Vector3( -40f, -40f, 4f ), new Angles( 0, -45, 0 ));
	}

	// ---------------------------------------------------------------- Tick & camera

	public void Update()
	{
		if ( wakeFlash > 0f )
		{
			wakeFlash = MathF.Max( 0f, wakeFlash - Time.Delta * 1.5f );
			UpdateHud();
		}
		if ( !Active ) return;
		if ( !Player.IsValid() || !system.IsVotvMode ) { End( false, silent: true ); return; }

		var dt = MathF.Min( Time.Delta, .1f );
		dreamElapsed += dt;
		TimeRemaining -= dt;

		if ( dreamLoop != null )
		{
			dreamLoop.Position = Player.EyePosition;
		}
		if ( nextScream <= 0f )
		{
			nextScream = Random.Shared.Float( 7f, 14f );
			var dir = Rotation.FromYaw( Random.Shared.Float( 0f, 360f ) ).Forward;
			VotvAudio.Play( $"/Game/audio/effects/dreamscream-{Random.Shared.Next( 1, 11 ):00}", Player.EyePosition + dir * 260f, .38f, Random.Shared.Float( .8f, 1.15f ), 1600f );
		}

		// Falling into the void always jolts you awake.
		if ( Player.WorldPosition.z < PocketOrigin.z - 420f ) { End( false ); return; }

		switch ( Kind )
		{
			case DreamKind.Base: TickDreamBase( dt ); break;
			case DreamKind.Run: TickDreamRun( dt ); break;
			case DreamKind.Mannequins: TickDreamMannequins( dt ); break;
			case DreamKind.Fill: TickDreamFill( dt ); break;
		}

		if ( Active && TimeRemaining <= 0f )
		{
			// Survival dreams (Base, Mannequins) succeed at 0s; escape dreams (Run, Fill) fail if time runs out.
			End( Kind is DreamKind.Base or DreamKind.Mannequins );
			return;
		}

		UpdateHud();
	}

	void TickDreamBase( float dt )
	{
		if ( !stalker.IsValid() ) return;
		var toPlayer = Player.WorldPosition - stalker.WorldPosition;
		var dist = toPlayer.Length;
		if ( dist < 38f && dreamElapsed > 2.5f ) { End( false ); return; }
		var speed = 78f + dreamElapsed * 1.4f;
		var flat = toPlayer.WithZ( 0 );
		if ( flat.Length > 1f )
		{
			stalker.WorldPosition += flat.Normal * (speed * dt);
			stalker.WorldPosition = stalker.WorldPosition.WithZ( stalker.WorldPosition.z.LerpTo( Player.WorldPosition.z, MathF.Min( 1f, dt * 3f ) ) );
			stalker.WorldRotation = Rotation.LookAt( flat.Normal, Vector3.Up );
		}
	}

	void TickDreamRun( float dt )
	{
		if ( exitGoal != Vector3.Zero && Player.WorldPosition.Distance( exitGoal ) < exitRadius )
		{
			VotvAudio.Play( "door_open", exitGoal, .8f );
			End( true );
			return;
		}
		if ( !wallGo.IsValid() ) return;
		var speed = 195f + MathF.Min( 45f, dreamElapsed * 2.5f );
		wallGo.LocalPosition += Vector3.Forward * (speed * dt);
		if ( wallGo.WorldPosition.x >= Player.WorldPosition.x - 22f ) End( false );
	}

	void TickDreamMannequins( float dt )
	{
		var eye = Player.EyePosition;
		var fwd = Player.EyeTransform.Forward.WithZ( 0 ).Normal;
		foreach ( var m in mannequins )
		{
			if ( !m.IsValid() ) continue;
			var toM = (m.WorldPosition + Vector3.Up * 40f - eye).WithZ( 0 );
			var dist = toM.Length;
			if ( dist < 34f && dreamElapsed > 2f ) { End( false ); return; }
			var watched = dist > 1f && Vector3.Dot( fwd, toM / dist ) > 0.42f;
			if ( watched ) continue;
			var step = (155f + dreamElapsed * 1.6f) * dt;
			m.WorldPosition -= toM.Normal * MathF.Min( step, MathF.Max( 0f, dist - 20f ) );
			m.WorldRotation = Rotation.LookAt( -toM.Normal, Vector3.Up );
		}
	}

	void TickDreamFill( float dt )
	{
		if ( exitGoal != Vector3.Zero && Player.WorldPosition.Distance( exitGoal ) < exitRadius )
		{
			VotvAudio.Play( "door_open", exitGoal, .8f );
			End( true );
			return;
		}
		waterZ += (14.5f + dreamElapsed * .18f) * dt;
		if ( waterGo.IsValid() ) waterGo.LocalPosition = new Vector3( 0, 0, waterZ );
		if ( extraLoop != null )
		{
			extraLoop.Position = PocketOrigin + new Vector3( 0, 0, waterZ );
		}
		if ( PocketOrigin.z + waterZ >= Player.EyePosition.z - 2f ) End( false );
	}

	/// <summary>VotV's dreamy camera lag (CameraRotationLagSpeed = 3.0) + subtle sway while inside a nightmare.</summary>
	public void Camera( ref CameraView view )
	{
		if ( !Active ) return;
		if ( !hasLagRot ) { laggedRot = view.Rotation; hasLagRot = true; }
		else laggedRot = Rotation.Slerp( laggedRot, view.Rotation, 1f - MathF.Exp( -8f * MathF.Min( Time.Delta, .05f ) ) );
		var sway = MathF.Sin( dreamElapsed * 1.7f ) * 1.6f;
		view.Rotation = laggedRot * Rotation.FromRoll( sway );
	}

	public void End( bool survived, bool silent = false )
	{
		if ( !Active ) return;
		Active = false;
		VotvDayNight.LocalDream = false;

		dreamLoop?.Stop(); dreamLoop = null;
		extraLoop?.Stop(); extraLoop = null;
		if ( arena.IsValid() ) arena.Destroy();
		arena = stalker = wallGo = waterGo = null;
		mannequins.Clear();

		if ( savedCam.IsValid() ) savedCam.BackgroundColor = savedBg;
		savedCam = null;

		if ( Player.IsValid() ) TeleportPlayer( savedPos, savedAngles );
		if ( silent ) { ClearHud(); return; }

		if ( survived )
		{
			wakeFlash = .7f;
			wakeFlashColor = new Color( .85f, .9f, .95f );
			system.Survival.ApplyDreamResult( survived: true );
			// dream_mann naturalWakeup (1271 -> 1381): progressAchievement('dream_mann') when the mannequin dream ends survived.
			if ( Kind == DreamKind.Mannequins ) VotvAdvancements.Report( Scene, "dream_mann" );
			system.Toast( "You wake up from a strange dream..." );
		}
		else
		{
			wakeFlash = 1f;
			wakeFlashColor = new Color( .85f, .06f, .05f );
			VotvAudio.Play( $"/Game/audio/effects/dreamscream-{Random.Shared.Next( 1, 11 ):00}", Player.IsValid() ? Player.EyePosition : savedPos, .85f, Random.Shared.Float( .92f, 1.08f ), 1200f );
			system.Survival.ApplyDreamResult( survived: false );
			system.Toast( "You jolt awake from a nightmare!" );
		}
		UpdateHud();
	}

	// ---------------------------------------------------------------- Dream HUD (dreamBlur + wake flash)

	const string Css = """
		.vd { font-family: Consolas; pointer-events: none; }
		.vd .full { position: absolute; left: 0px; top: 0px; width: 100%; height: 100%; }
		.vd .blur { box-shadow: inset 0px 0px 220px 90px #000000ee; backdrop-filter: blur( 1.2px ) saturate( 0.45 ); }
		.vd .banner { position: absolute; left: 0px; top: 38px; width: 100%; flex-direction: column; align-items: center; gap: 4px; }
		.vd .title { font-size: 20px; color: #e2d8d8cc; text-shadow: 0px 0px 12px #000000; letter-spacing: 2px; }
		.vd .sub { font-size: 13px; color: #b49c9caa; text-shadow: 0px 0px 8px #000000; }
		""";

	void EnsureHud()
	{
		if ( hudGo.IsValid() ) return;
		hudGo = new GameObject( true, "VotV Dream HUD" ) { NetworkMode = NetworkMode.Never };
		var screen = hudGo.AddComponent<ScreenPanel>();
		screen.ZIndex = 94;
		var root = screen.GetPanel();
		root.StyleSheet.AddInline( Css, "votv-dream" );
		root.AddClass( "vd" );
		blurOverlay = root.Add.Panel( "full blur" );
		var banner = root.Add.Panel( "banner" );
		bannerTitle = banner.Add.Label( "", "title" );
		bannerSub = banner.Add.Label( "", "sub" );
		flashOverlay = root.Add.Panel( "full" );
	}

	void UpdateHud()
	{
		if ( !Active && wakeFlash <= .005f ) { ClearHud(); return; }
		EnsureHud();
		VotvUi.Show( blurOverlay, Active );
		VotvUi.Show( bannerTitle, Active );
		VotvUi.Show( bannerSub, Active );
		if ( Active )
		{
			VotvUi.Set( bannerTitle, Prompt );
			VotvUi.Set( bannerSub, $"{MathF.Max( 0f, TimeRemaining ):0}s" );
		}
		VotvUi.Show( flashOverlay, wakeFlash > .005f );
		if ( wakeFlash > .005f )
		{
			flashOverlay.Style.BackgroundColor = wakeFlashColor.WithAlpha( wakeFlash * .7f );
		}
	}

	public void ClearHud()
	{
		if ( hudGo.IsValid() ) hudGo.Destroy();
		hudGo = null;
		blurOverlay = flashOverlay = null;
		bannerTitle = bannerSub = null;
	}

	[ConCmd( "votv_dream" )]
	public static void DreamCommand( string which = "" )
	{
		var sys = Game.ActiveScene?.GetAllComponents<VotvPlayerSystem>().FirstOrDefault();
		if ( sys is null || !sys.IsVotvMode ) { Sandbox.Internal.GlobalGameNamespace.Log.Warning( "votv_dream: enter VotV mode (P) first." ); return; }
		if ( sys.Dream.Active ) { sys.Dream.End( false ); return; }
		var key = (which ?? "").Trim().ToLowerInvariant();
		switch ( key )
		{
			case "base" or "dreambase": sys.Dream.Start( DreamKind.Base ); break;
			case "run" or "corridor": sys.Dream.Start( DreamKind.Run ); break;
			case "mann" or "mannequins": sys.Dream.Start( DreamKind.Mannequins ); break;
			case "fill" or "water": sys.Dream.Start( DreamKind.Fill ); break;
			default: sys.Dream.StartRandom(); break;
		}
	}
}
