using System;

namespace Votv;

/// <summary>The item in hand (its first-person model) and what each tool does with it. Placed ropes and nails live here too.</summary>
sealed class VotvTools( VotvPlayerSystem system )
{
	const float DigReach = 95, DigRadius = 40, StringReach = 300, StringMaxLength = 300;
	const float SpotRadius = 48, DetectRange = 2500 * UnrealSpace.Scale, ScrubReach = 100, ScrubInterval = .4f, TetherMin = 8;
	// VotV list_weapons exact damage values: crowbar 10 (force 2500), shovel 5 (10000), tool_h 6 (500), tool_w 3 (500), pickaxe 15 (1000).
	internal const float CrowbarDamage = 10f;
	const float ShovelDamage = 5f, HammerDamage = 6f, WrenchDamage = 3f;
	const int MaxRopes = 32, MaxMarks = 24;
	const float WrenchReach = 100, CrowbarReach = 105, HammerReach = 95, ModuleReach = 100, PosterReach = 120, TossSpeed = 450;
	const float PourReach = 105;
	const float SlashStrike = .35f, WorkStrike = .38f, Hitstop = .05f;
	const float NailDepth = 18, NailTear = 48, MaxBreakableSize = 120;
	const int MaxNails = 64;
	// Fallback hits for crates lacking a list_breakableProps row (real crate = 100 HP = 10 crowbar hits, wbox = 200 HP = 20 hits).
	internal const int CrateHits = 12;
	// Real pak paths: VotV swing whooshes and physics impacts.
	static readonly string[] SwingSounds = { "/Game/audio/effects/swing", "/Game/audio/effects/swing1", "/Game/audio/effects/swing2" };
	const string NailSound = "/Game/audio/effects/physics/impact/impact_wood_0001";
	const string PrySound = "/Game/audio/effects/physics/scrape/wood_scrape";
	const string ScrapeSound = "/Game/audio/effects/physics/scrape/metal_scrape";
	internal const string CrateHitSound = "/Game/audio/effects/physics/impact/impact_crate-0";
	internal const string CrateBreakSound = "/Game/audio/effects/physics/break/break_wood_";
	/// <summary>What prop_gascan and the ATV's fuelUp play.</summary>
	const string PourSound = "/Game/audio/effects/fuel1";
	const string BeepSound = "/Game/audio/effects/detectBeep";
	internal const string BagSound = "/Game/audio/effects/garbage_use";
	/// <summary>prop_sponge plays wade_Cue, which picks among wade_1..8.</summary>
	const string ScrubSound = "/Game/audio/effects/physics/footsteps/wade_";
	static readonly string[] CrateWords = { "crate", "woodbox", "wood_box", "box_wood", "supply", "plank", "pallet" };
	static readonly Color StringColor = new( .75f, .62f, .38f );

	/// <summary>A rope end: a point on an object (so it follows it), or a fixed world point.</summary>
	internal record struct Pin( GameObject Object, Vector3 Point )
	{
		public readonly bool Alive => Object is null || (Object.IsValid() && Object.Active);
		public readonly Vector3 World => Object is null ? Point : Object.WorldTransform.PointToWorld( Point );
		/// <summary>The body a rope can move here, or null for an anchor.</summary>
		public readonly Rigidbody Body
		{
			get
			{
				var body = Object.IsValid() ? Object.GetComponentInParent<Rigidbody>() : null;
				return body.IsValid() && body.MotionEnabled && !body.IsProxy && body.PhysicsBody.IsValid() ? body : null;
			}
		}

		public static Pin At( SceneTraceResult hit )
		{
			var go = hit.Collider?.GameObject ?? hit.GameObject;
			var body = hit.Component as Rigidbody ?? (go.IsValid() ? go.GetComponentInParent<Rigidbody>() : null);
			return body.IsValid()
				? new Pin( body.GameObject, body.WorldTransform.PointToLocal( hit.HitPosition ) )
				: new Pin( null, hit.HitPosition );
		}
	}

	sealed class Rope
	{
		public Pin A, B;
		public float Length;
		public GameObject Line;
		/// <summary>Set for a hook tether (the same on every machine), which also shows its two hook heads.</summary>
		public Guid Id;
		public GameObject HeadA, HeadB;
	}

	/// <summary>One driven nail: holds a prop frozen against static scenery, or welded to another body.</summary>
	sealed class Nail
	{
		public Rigidbody Body, Weld;
		public bool Welded;
		public GameObject Anchor, Pin;
		/// <summary>The nail head and its direction in the prop's space.</summary>
		public Vector3 Point, Normal;
		/// <summary>The prop's mass centre and rotation in the welded body's space.</summary>
		public Vector3 Offset;
		public Rotation Turn;
		public Vector3 World => Body.WorldTransform.PointToWorld( Point );
		public bool Alive => Body.IsValid() && Body.GameObject.Active && Anchor.IsValid() && Anchor.Active
			&& (!Welded || (Weld.IsValid() && Weld.GameObject.Active));
	}

	readonly List<Rope> ropes = new();
	readonly List<Nail> nails = new();
	readonly List<(GameObject Mark, RealTimeUntil Ends)> marks = new();

	GameObject held, handLight, posterGhost;
	/// <summary>The held model's grip point (model space) and its turn from the view (<see cref="Pose"/>).</summary>
	Vector3 heldCenter;
	float heldScale;
	Rotation heldTurn = Rotation.Identity;
	TimeSince sinceSwing = 10, sinceBite = 10;
	float swingDuration = .45f, swingHitAt, swingHitTime;
	bool swingConnected, swingSlash;
	Action swingImpact;
	Vector3 punchAngle, punchVel;

	readonly VotvHook hook = new( system );
	TimeUntil nextBeep;
	/// <summary>A live reading shown in place of the held item's hint (throw power, cable, metal detector).</summary>
	static string status;

	Pin? pending;
	GameObject pendingLine;

	PlayerController Player => system.Player;
	Scene Scene => system.Scene;
	VotvItem Item => system.Inventory.Equipped;

	public static string Hint( VotvItemKind kind ) => status ?? kind switch
	{
		VotvItemKind.Shovel => "LMB dig",
		VotvItemKind.Hook => "Hold LMB to charge, release to throw",
		VotvItemKind.MetalDetector => "Sweep for buried things  ·  LMB ping",
		VotvItemKind.TrashBag => "LMB bag a trash pile",
		VotvItemKind.Sponge => "Hold LMB to scrub grime",
		VotvItemKind.String => "LMB pin each end",
		VotvItemKind.Flashlight => "LMB light",
		VotvItemKind.Food => "LMB eat",
		VotvItemKind.Paper => "LMB read",
		VotvItemKind.Container => "LMB open",
		VotvItemKind.Wrench => "LMB / E unscrew panels & bolts",
		VotvItemKind.Crowbar => "LMB pry doors, smash crates, pull nails",
		VotvItemKind.Hammer => "LMB nail prop to surface  ·  RMB unnail",
		VotvItemKind.Module => "LMB / E on desk/radar slot (TURN POWER OFF FIRST!)",
		VotvItemKind.Keycard => "LMB / E swipe on keypad card slot",
		VotvItemKind.Poster => "LMB stick poster to wall",
		VotvItemKind.GarbagePile => "LMB toss",
		VotvItemKind.GasCan => "LMB / E pour gas (Burner valve or ATV)",
		VotvItemKind.Medkit => "LMB heal wounds",
		_ => "LMB use"
	};

	// ---------------------------------------------------------------- the hand

	public void ShowHeld( VotvItem item )
	{
		// Trash is carried as its clump; a wall poster (only a decal) as its rolled-up poster mesh.
		var pile = item.Stashed.IsValid() ? item.Stashed.GetComponent<VotvGarbagePile>( true ) : null;
		var model = pile.IsValid() ? Model.Load( pile.BallModel ) : item.Stashed.IsValid() ? VotvInventory.ModelOf( item.Stashed ) : null;
		if ( (model is null || model.IsError) && !string.IsNullOrEmpty( item.ModelPath ) ) model = Model.Load( item.ModelPath );
		if ( (model is null || model.IsError) && item.Kind == VotvItemKind.Poster ) model = Model.Load( VotvDecal.RolledPosterModel );
		if ( model is null || model.IsError ) model = Model.Load( "models/dev/box.vmdl" );
		held = new GameObject( true, "VotV held item" ) { NetworkMode = NetworkMode.Never };
		held.Tags.Add( "firstperson", "viewmodel" );
		var renderer = held.AddComponent<ModelRenderer>();
		renderer.RenderOptions.Game = false;
		renderer.RenderOptions.Overlay = true;
		renderer.Model = model;
		if ( pile.IsValid() && !string.IsNullOrEmpty( pile.MaterialOverride ) && Material.Load( pile.MaterialOverride ) is { IsError: false } material )
			renderer.MaterialOverride = material;
		renderer.RenderType = ModelRenderer.ShadowRenderType.Off;
		var bounds = model.Bounds;
		var pose = Pose( item.Kind, bounds.Size );
		heldScale = MathF.Min( 1, pose.Size / MathF.Max( 1, MathF.Max( bounds.Size.x, MathF.Max( bounds.Size.y, bounds.Size.z ) ) ) );
		heldCenter = bounds.Mins + bounds.Size * pose.Grip;
		heldTurn = pose.Turn;
	}

	/// <summary>
	/// How a tool sits in the right hand: its turn from the view, the grip as a fraction of the mesh bounds (placed at the
	/// hand and swung about), and its longest side in inches. From the pak meshes' axes after the mount's Y mirror:
	/// tools_hammer, tools_wrench, crowbar and newshovel run along +Z with the working end on top; the hammer's claw
	/// points +X (face -X), the crowbar's hook curls to -X, the flashlight's lens is at -X, the wrench is flat in XZ,
	/// newMetalDetector's coil is at the bottom with the arm cuff up and back (-X), and garbageBag_roll lies along X.
	/// </summary>
	static (Rotation Turn, Vector3 Grip, float Size) Pose( VotvItemKind kind, Vector3 size ) => kind switch
	{
		// Face forward, head tipped ahead of the hand, held low on the handle.
		VotvItemKind.Hammer => (Rotation.FromPitch( 25 ) * Rotation.FromYaw( 180 ), new( .47f, .5f, .25f ), 14),
		// Flat side to the camera, jaw up and leaning forward.
		VotvItemKind.Wrench => (Rotation.FromPitch( 25 ) * Rotation.FromYaw( 90 ), new( .5f, .5f, .2f ), 12),
		// Hook curling forward, held near the straight end.
		VotvItemKind.Crowbar => (Rotation.FromPitch( 30 ) * Rotation.FromYaw( 180 ), new( .55f, .5f, .15f ), 20),
		// Blade ahead and down, D-grip in the hand.
		VotvItemKind.Shovel => (Rotation.FromPitch( 120 ), new( .5f, .5f, .05f ), 26),
		VotvItemKind.Flashlight => (Rotation.FromYaw( 180 ), new( .3f, .5f, .5f ), 10),
		// Held by the cuff, coil out in front near the ground.
		VotvItemKind.MetalDetector => (Rotation.Identity, new( .15f, .5f, .8f ), 26),
		VotvItemKind.TrashBag => (Rotation.FromYaw( 90 ), new( .5f, .5f, .5f ), 10),
		// Rolled-up poster tube (cylinder runs along local Y) held angled forward in the right hand.
		VotvItemKind.Poster => (Rotation.FromPitch( 18 ) * Rotation.FromYaw( 75 ), new( .5f, .5f, .5f ), 16),
		// By the handle on top, spout forward.
		VotvItemKind.GasCan => (Rotation.Identity, new( .5f, .5f, .85f ), 13),
		// A flat pack or sheet (mre, papers) faces the camera instead of showing its edge.
		VotvItemKind.Food or VotvItemKind.Paper or VotvItemKind.Generic when size.z < MathF.Min( size.x, size.y ) * .5f
			=> (Rotation.FromPitch( -55 ), new( .5f, .5f, .5f ), 10),
		_ => (Rotation.Identity, new( .5f, .5f, .5f ), 13)
	};

	public void Unequip()
	{
		system.Inventory.ClearEquipped();
		if ( held.IsValid() ) held.Destroy();
		if ( handLight.IsValid() ) handLight.Destroy();
		if ( posterGhost.IsValid() ) posterGhost.Destroy();
		held = handLight = posterGhost = null;
		swingImpact = null;
		swingConnected = false;
		swingHitAt = swingHitTime = 0;
		swingDuration = .001f;
		hook.Retract( false );
		status = null;
		CancelPin();
	}

	void AddPunch( float pitch, float yaw, float roll ) => punchVel += new Vector3( pitch, yaw, roll ) * VotvSettings.ViewPunch;

	static float SmoothStep( float a, float b, float x )
	{
		var t = Math.Clamp( (x - a) / MathF.Max( b - a, 1e-4f ), 0f, 1f );
		return t * t * (3f - 2f * t);
	}

	public void PunchCamera( ref CameraView view )
	{
		// Half-Life style spring-damped view punch on melee swings and impacts (never permanently shifts aim).
		var dt = MathF.Min( Time.Delta, .05f );
		if ( punchAngle.LengthSquared > 1e-6f || punchVel.LengthSquared > 1e-6f )
		{
			punchVel += (-punchAngle * 240f - punchVel * 22f) * dt;
			punchAngle += punchVel * dt;
			if ( punchAngle.Length < .005f && punchVel.Length < .05f ) punchAngle = punchVel = Vector3.Zero;
			else view.Rotation *= Rotation.From( punchAngle.x, punchAngle.y, punchAngle.z );
		}
	}

	public void PlaceHeld( CameraComponent camera, in CameraView view )
	{
		var visible = system.IsVotvMode && !system.Movement.Seated && !system.Survival.Sleeping && !system.Dream.Active && Player.IsValid() && !Player.ThirdPerson;
		if ( held.IsValid() )
		{
			held.Enabled = visible;
			var kind = Item?.Kind;
			var t = (float)sinceSwing;
			if ( swingConnected )
				t = MathF.Min( t, swingHitAt ) + MathF.Max( 0, t - swingHitTime - Hitstop );
			var u = t / swingDuration;
			var swingRot = Rotation.Identity;
			var handOff = Vector3.Zero;

			if ( u < 1 )
			{
				if ( kind is VotvItemKind.Crowbar or VotvItemKind.Tool )
				{
					var dir = swingSlash ? -1f : 1f;
					var windup = 1f - SmoothStep( .19f, SlashStrike, u );
					windup *= SmoothStep( 0f, .19f, u );
					var strike = SmoothStep( .19f, SlashStrike, u );
					var follow = SmoothStep( SlashStrike, .52f, u );
					var recovery = 1f - SmoothStep( SlashStrike, 1f, u );
					var recoil = swingConnected ? MathF.Sin( follow * MathF.PI ) : -follow;
					var pitch = (-28f * windup + (53f - 28f * recoil) * strike) * recovery;
					var yaw = (-12f * windup + (26f - 14f * recoil) * strike) * dir * recovery;
					var roll = (-20f * windup + (43f - 22f * recoil) * strike) * dir * recovery;
					swingRot = Rotation.FromYaw( yaw ) * Rotation.FromPitch( pitch ) * Rotation.FromRoll( roll );
					handOff = new Vector3( -3f * windup + (7f - 3f * recoil) * strike,
						2f * windup - (6f - 4f * recoil) * strike, 3f * windup - (2f - 3f * recoil) * strike ) * recovery;
				}
				else if ( kind is VotvItemKind.Hammer or VotvItemKind.Wrench or VotvItemKind.Shovel )
				{
					float s;
					if ( u < .20f ) s = -.25f * SmoothStep( 0f, .20f, u );
					else if ( u < WorkStrike ) s = -.25f + 1.25f * MathF.Pow( (u - .20f) / (WorkStrike - .20f), .65f );
					else s = 1f - SmoothStep( WorkStrike, 1f, u );
					if ( swingConnected && u >= WorkStrike )
						s -= .28f * MathF.Sin( Math.Clamp( (u - WorkStrike) / .27f, 0f, 1f ) * MathF.PI );
					swingRot = kind switch
					{
						VotvItemKind.Wrench => Rotation.FromRoll( s * 65f ) * Rotation.FromPitch( s * 25f ),
						VotvItemKind.Hammer => Rotation.FromPitch( s * 55f ) * Rotation.FromYaw( s * 14f ),
						_ => Rotation.FromPitch( s * 38f ) * Rotation.FromYaw( s * 18f )
					};
					handOff = new Vector3( s * 6f, -s * 4f, -s * 2f );
				}
				else
				{
					var swing = MathF.Sin( u * MathF.PI );
					swingRot = Rotation.FromPitch( swing * 55f );
					handOff = new Vector3( swing * 8f, 0, -swing * 4f );
				}
			}

			var grip = kind switch
			{
				VotvItemKind.Hammer => new Vector3( 16, -7.5f, -7 ),
				VotvItemKind.Wrench => new Vector3( 17, -7.5f, -7 ),
				VotvItemKind.Crowbar or VotvItemKind.Tool => new Vector3( 18, -9, -9 ),
				_ => new Vector3( 20, -9, -8 )
			};
			var turn = swingRot * heldTurn;
			var local = new Transform( grip + new Vector3( handOff.x, -handOff.y, handOff.z ) - turn * (heldCenter * heldScale), turn, heldScale );
			// Remap view-space depth so zoom and the player's world FOV leave held-item framing alone.
			var targetTan = MathF.Tan( 44f * (MathF.PI / 180f) ) * (9f / 16f);
			if ( camera.FovAxis == CameraComponent.Axis.Horizontal && camera.ScreenRect.Height > 0 )
				targetTan *= camera.ScreenRect.Width / camera.ScreenRect.Height;
			var depth = targetTan / MathF.Tan( Math.Clamp( view.FieldOfView, 1f, 179f ) * (MathF.PI / 360f) );
			held.WorldTransform = (view.Transform with { Scale = new Vector3( depth, 1f, 1f ) }).ToWorld( local );
			held.Transform.ClearInterpolation();
		}
		if ( handLight.IsValid() )
		{
			handLight.WorldPosition = VotvMovement.FlashlightOrigin( Scene, Player, view, 8f, -5f );
			handLight.WorldRotation = view.Rotation;
		}
	}

	/// <summary>LMB with the item in hand.</summary>
	public void Primary()
	{
		if ( Item == null ) return;
		if ( VotvEffects.Smokable( Item ) ) { Smoke( Item ); return; }
		// By what it is, not only its kind: catalog spawns can come through as plain props.
		if ( VotvSurvival.Medical( Item.PropId, Item.ActorClass ) != null )
		{
			if ( sinceBite < .4f ) return;
			sinceBite = 0;
			system.Survival.Heal( Item );
			return;
		}
		if ( VotvSurvival.Family( Item.PropId, Item.ActorClass ) != null ) { Eat( Item ); return; }
		switch ( Item.Kind )
		{
			case VotvItemKind.Shovel: Dig(); break;
			case VotvItemKind.Hook: hook.BeginCharge(); break;
			case VotvItemKind.MetalDetector: Ping(); break;
			case VotvItemKind.TrashBag: BagPile(); break;
			case VotvItemKind.Sponge: Scrub( true ); break;
			case VotvItemKind.String: PlacePin(); break;
			case VotvItemKind.Flashlight: ToggleHandLight(); break;
			case VotvItemKind.Food: Eat( Item ); break;
			case VotvItemKind.Paper: system.Inventory.Read( Item ); break;
			case VotvItemKind.Container: system.Inventory.Open( Item ); break;
			case VotvItemKind.Wrench: UseWrench(); break;
			case VotvItemKind.Crowbar: UseCrowbar(); break;
			case VotvItemKind.Hammer: UseHammer(); break;
			case VotvItemKind.Module: UseModule(); break;
			case VotvItemKind.Keycard: UseKeycard(); break;
			case VotvItemKind.Poster: StickPoster(); break;
			case VotvItemKind.GarbagePile: Toss(); break;
			case VotvItemKind.GasCan: UseGasCan(); break;
			case VotvItemKind.Tool: UseMeleeTool(); break;
			default:
				if ( !UseSpecialHeld() ) StartSwing( .35f );
				break;
		}
	}

	bool UseSpecialHeld()
	{
		var item = Item;
		if ( item == null || !Player.IsValid() ) return false;
		var key = $"{item.PropId} {item.ActorClass} {item.DisplayName}".ToLowerInvariant();

		// Fishing rod: cast / reel in any WaterVolume
		if ( VotvFishing.IsRod( item ) ) { system.Fishing.Primary(); return true; }

		// Medical items held in hand
		if ( VotvSurvival.Medical( item.PropId, item.ActorClass ) != null ) return system.Survival.Heal( item );

		// Wearable equipment: equip straight from hand
		if ( VotvEquipment.IsWearable( item ) ) return system.Equipment.Equip( item );

		// Fire extinguisher: spray foam to extinguish burning & push light props
		if ( key.Contains( "fireext" ) || key.Contains( "extinguisher" ) )
		{
			if ( !Swing( .3f ) ) return true;
			system.Effects.Extinguish();
			var eye = Player.EyePosition;
			var fwd = Player.EyeTransform.Forward;
			VotvAudio.PlayNetworked( "/Game/audio/effects/steam", eye + fwd * 24f, .7f, 1.15f );
			var hit = Aim( 180f );
			if ( hit.Hit && hit.GameObject?.GetComponentInParent<Rigidbody>() is { MotionEnabled: true } rb && rb.Mass < 35f )
			{
				rb.Sleeping = false;
				rb.Velocity += fwd * 120f + Vector3.Up * 25f;
			}
			system.Toast( "Sprayed fire extinguisher!" );
			return true;
		}

		// Wall fixer / wall foam: patches grime_crack decals
		if ( key.Contains( "wallfixer" ) || key.Contains( "wallfoam" ) )
		{
			if ( !Swing( .45f ) ) return true;
			var hit = Aim( 130f );
			var crack = Scene.GetAllComponents<VotvDecal>()
				.Where( d => d.IsValid() && d.GameObject.Active && (d.GameObject.Name.Contains( "crack", StringComparison.OrdinalIgnoreCase ) || (d.TextureUrl ?? "").Contains( "crack", StringComparison.OrdinalIgnoreCase ))
					&& d.WorldPosition.Distance( hit.Hit ? hit.HitPosition : Player.EyePosition + Player.EyeTransform.Forward * 70f ) < 52f )
				.MinBy( d => d.WorldPosition.Distance( hit.Hit ? hit.HitPosition : Player.EyePosition ) );
			if ( crack.IsValid() )
			{
				var sync = VotvWorldSync.Find( Scene );
				if ( sync.IsValid() ) sync.RequestScrub( crack.GameObject.Id, crack.WorldPosition );
				else crack.GameObject.Destroy();
				VotvAudio.PlayNetworked( "/Game/audio/effects/physics/impact/concrete_damage_1", crack.WorldPosition, .6f );
				system.Toast( "Patched wall crack!" );
			}
			else system.Toast( "Aim at a wall crack to patch it." );
			return true;
		}

		// Broom / Mop: cleans nearby grime decals or sweeps trash
		if ( key.Contains( "broom" ) || key.Contains( "mop" ) )
		{
			Scrub( true );
			return true;
		}

		// Watering can: waters aimed farm pot / outdoor plot
		if ( key.Contains( "watercan" ) )
		{
			if ( !Swing( .45f ) ) return true;
			var hit = Aim( 120f );
			var pot = hit.Hit ? hit.GameObject?.GetComponentInParent<VotvFarmPot>() : null;
			pot ??= Scene.GetAllComponents<VotvFarmPot>().Where( p => p.IsValid() && p.WorldPosition.Distance( Player.WorldPosition ) < 110f ).MinBy( p => p.WorldPosition.Distance( Player.WorldPosition ) );
			if ( pot.IsValid() ) { pot.RequestWater( .75f ); system.Toast( "Watered plant!" ); }
			else system.Toast( "Aim at a planter pot or garden plot to water." );
			return true;
		}

		// Farm seed packs: plant into aimed pot or outdoor dirt
		if ( VotvFarmPot.ResolveSeed( item.PropId ?? item.DisplayName ) is { } seedId )
		{
			if ( !Swing( .45f ) ) return true;
			var hit = Aim( 120f );
			var pot = hit.Hit ? hit.GameObject?.GetComponentInParent<VotvFarmPot>() : null;
			if ( pot.IsValid() && !pot.HasPlant )
			{
				pot.RequestPlant( seedId );
				system.Inventory.ConsumeEquipped();
				system.Toast( "Planted seed in pot!" );
				return true;
			}
			if ( hit.Hit && hit.Normal.z > .65f && Networking.IsHost && VotvFarmPot.TryPlantOnGround( Scene, hit.HitPosition, seedId ) )
			{
				system.Inventory.ConsumeEquipped();
				system.Toast( "Planted seed in soil!" );
				return true;
			}
			system.Toast( "Aim at an empty planter pot or outdoor ground to plant." );
			return true;
		}

		// Physical cash / point sacks: redeem into shared base points
		if ( VotvAtm.CashValue( item.PropId, item.ActorClass ) is > 0 and var value )
		{
			if ( !Networking.IsHost )
			{
				system.Toast( "Drop cash beside an ATM to deposit it." );
				return true;
			}
			var recv = VotvReceiver.Of( Scene );
			if ( !recv.IsValid() || item.Stashed?.GetComponent<VotvPropMeta>( true ) is { ValidForRedemption: false } ) return true;
			recv.AddPoints( value );
			system.Inventory.ConsumeEquipped();
			VotvAudio.PlayNetworked( "/Game/audio/effects/button_keypad_success", Player.EyePosition, .7f );
			system.Toast( $"Deposited +{value} points!" );
			return true;
		}

		return false;
	}

	// ---------------------------------------------------------------- posters and trash

	/// <summary>
	/// Where the held poster would go: flat on the aimed surface, a quarter inch proud, its top up (on floors and ceilings,
	/// away from the player). prop_poster_C does the same from the hit normal; moving props don't take posters.
	/// </summary>
	bool PosterAim( out Vector3 position, out Rotation rotation )
	{
		position = default;
		rotation = Rotation.Identity;
		if ( !Player.IsValid() ) return false;
		var hit = Aim( PosterReach );
		if ( !hit.Hit || hit.GameObject?.GetComponentInParent<Rigidbody>() is { MotionEnabled: true } ) return false;
		var normal = hit.Normal;
		var up = Vector3.Up - normal * Vector3.Dot( Vector3.Up, normal );
		if ( up.Length < .1f ) up = Rotation.FromYaw( Player.EyeTransform.Rotation.Yaw() ).Forward;
		rotation = Rotation.LookAt( -normal, up.Normal );
		position = hit.HitPosition + normal * .25f;
		return true;
	}

	/// <summary>The see-through poster where LMB would stick the held one (this machine only).</summary>
	void UpdatePosterGhost()
	{
		var texture = Item?.Kind == VotvItemKind.Poster && system.IsVotvMode && !system.Movement.Seated ? VotvDecal.PosterTexture( Item ) : null;
		if ( texture is null || !PosterAim( out var position, out var rotation ) )
		{
			if ( posterGhost.IsValid() ) posterGhost.Destroy();
			posterGhost = null;
			return;
		}
		if ( posterGhost?.GetComponent<VotvDecal>() is not { } shown || shown.TextureUrl != texture )
		{
			if ( posterGhost.IsValid() ) posterGhost.Destroy();
			posterGhost = new GameObject( false, "VotV poster ghost" ) { NetworkMode = NetworkMode.Never };
			var decal = posterGhost.AddComponent<VotvDecal>();
			(decal.TextureUrl, decal.Size, decal.Depth, decal.Opacity) = (texture, VotvDecal.PosterSize, VotvDecal.PosterDepth, .45f);
			posterGhost.Enabled = true;
		}
		posterGhost.WorldPosition = position;
		posterGhost.WorldRotation = rotation;
	}

	/// <summary>LMB with a poster: the host puts it on the wall for everyone and it leaves the hand.</summary>
	void StickPoster()
	{
		var item = Item;
		var texture = VotvDecal.PosterTexture( item );
		if ( texture is null ) { system.Toast( "This poster has no picture to put up." ); return; }
		if ( !PosterAim( out var position, out var rotation ) ) { system.Toast( "Aim at a wall to stick the poster." ); return; }
		var sync = VotvWorldSync.Find( Scene );
		if ( sync is null && !Networking.IsHost ) { system.Toast( "Only the host can put posters up here." ); return; }
		if ( sync is not null )
		{
			if ( Networking.IsHost && item.InventoryId == Guid.Empty ) item.InventoryId = Guid.NewGuid();
			sync.RequestPoster( item.InventoryId, position, rotation );
		}
		else
		{
			system.Inventory.Remove( item );
			VotvDecal.CreatePoster( texture, position, rotation );
		}
		VotvAudio.PlayNetworked( "paper", position );
	}

	/// <summary>LMB with trash: thrown as a clump, which lands as a pile (<see cref="VotvGarbagePile"/>).</summary>
	void Toss()
	{
		var item = Item;
		var sync = VotvWorldSync.Find( Scene );
		if ( !Player.IsValid() || (sync is null && !Networking.IsHost) ) return;
		var eye = Player.EyeTransform;
		var position = Scene.Trace.Ray( eye.Position, eye.Position + eye.Forward * 30 ).Radius( 8 ).IgnoreGameObjectHierarchy( Player.GameObject ).Run().EndPosition;
		var rotation = Rotation.FromYaw( eye.Rotation.Yaw() );
		var velocity = Player.Velocity + eye.Forward * TossSpeed + Vector3.Up * 60;
		system.Inventory.DropAt( item, position, rotation, velocity );
	}

	/// <summary>LMB with the gas can: works the aimed hotspot (the cremator's gas valve) or control, else fuels the ATV.</summary>
	void UseGasCan()
	{
		if ( !Swing( .6f ) || !Player.IsValid() || PressAimed( PourReach, c => c is not BaseChair ) ) return;
		var hit = Aim( PourReach );
		if ( hit.Hit && hit.GameObject.IsValid() && hit.GameObject.GetComponentInParent<VotvAtv>().IsValid() ) FuelAtv( hit.HitPosition );
		else system.Toast( "Aim at the burner's gas valve or the ATV." );
	}

	/// <summary>
	/// Pours the gas can into the ATV at <paramref name="at"/>: the host fills the tank (VotvAtv.HostRefuel plays fuel1 at
	/// the fuel box). shortcut: the can has no amount, so it is a full 100 and is kept, like the fuel box's own use.
	/// </summary>
	public void FuelAtv( Vector3 at )
	{
		sinceSwing = 0;
		var atv = Scene.GetAllComponents<VotvAtv>().Where( a => a.WorldPosition.Distance( at ) < 200 ).MinBy( a => a.WorldPosition.Distance( at ) );
		if ( atv is null ) { VotvAudio.PlayNetworked( PourSound, at ); return; }
		if ( atv.Fuel >= 100 ) { system.Toast( "The tank is full." ); return; }
		atv.RequestRefuel( 100f );
		system.Toast( "Refuelled the ATV." );
	}

	void UseKeycard()
	{
		sinceSwing = 0;
		if ( !Player.IsValid() ) return;
		var ray = Player.EyeTransform.ForwardRay;
		var hit = Scene.Trace.Ray( ray, 105f ).IgnoreGameObjectHierarchy( Player.GameObject ).Run();
		if ( !hit.Hit || !hit.GameObject.IsValid() ) return;
		var press = hit.GameObject.GetComponentInParent<Component.IPressable>();
		if ( press != null && press.GetType().Name is "VotvKeypadCardSlot" or "VotvKeypadKey" )
			press.Press( new Component.IPressable.Event { Source = Player, Ray = ray } );
	}

	/// <summary>Takes the wheel from the context menu while the hook is out, or while aiming at a tether's end.</summary>
	public bool Wheel( float delta )
	{
		if ( hook.Wheel( delta ) ) return true;
		if ( AimedTether() is not { } tether ) return false;
		VotvWorldSync.HookRope( Scene, tether.Id, Math.Clamp( tether.Length - MathF.Sign( delta ) * 15, TetherMin, VotvHook.Reach ) );
		return true;
	}

	/// <summary>R: takes back the hook, an aimed tether or a half-tied string. False if there was none.</summary>
	public bool Cancel()
	{
		if ( pending != null ) { CancelPin(); return true; }
		if ( hook.Retract( true ) ) return true;
		if ( AimedTether() is not { } tether ) return false;
		VotvShared.Play( "hook", Player.EyePosition, 1, .8f );
		VotvWorldSync.HookRope( Scene, tether.Id, 0 );
		return true;
	}

	/// <summary>RMB with the hook: ties the second end, or retracts. False if the hook is idle.</summary>
	public bool HookSecondary() => hook.Secondary();

	/// <summary>Held buttons, every frame in VotV mode: releasing the hook's charge, scrubbing, and holding LMB to chain melee swings.</summary>
	public void HandInput( bool free )
	{
		hook.HandInput( free && Item?.Kind == VotvItemKind.Hook );
		// The press itself goes through Primary.
		if ( free && Item?.Kind == VotvItemKind.Sponge && Input.Down( "attack1" ) && !Input.Pressed( "attack1" ) ) Scrub( false );
		if ( free && Item?.Kind is VotvItemKind.Crowbar or VotvItemKind.Tool && Input.Down( "attack1" ) && !Input.Pressed( "attack1" ) && sinceSwing >= swingDuration )
		{
			if ( Item.Kind == VotvItemKind.Crowbar ) UseCrowbar();
			else UseMeleeTool();
		}
	}

	/// <summary>With the hook in hand, the tether with an end under the crosshair.</summary>
	Rope AimedTether()
	{
		if ( Item?.Kind != VotvItemKind.Hook || !Player.IsValid() ) return null;
		var eye = Player.EyePosition;
		var forward = Player.EyeTransform.Forward;
		var hit = Aim( VotvHook.Reach );
		var limit = hit.Hit ? eye.Distance( hit.HitPosition ) + 6 : VotvHook.Reach;
		Rope best = null;
		var closest = 8f;
		foreach ( var rope in ropes )
		{
			if ( rope.Id == Guid.Empty || !rope.A.Alive || !rope.B.Alive ) continue;
			foreach ( var end in new[] { rope.A.World, rope.B.World } )
			{
				var along = Vector3.Dot( end - eye, forward );
				var off = (eye + forward * along).Distance( end );
				if ( along < 0 || along > limit || off > closest ) continue;
				best = rope;
				closest = off;
			}
		}
		return best;
	}

	// ---------------------------------------------------------------- metal detector, trash bags, sponge

	internal static string Bar( float fraction )
	{
		var filled = (int)MathF.Round( Math.Clamp( fraction, 0, 1 ) * 8 );
		return $"[{new string( '|', filled )}{new string( '.', 8 - filled )}]";
	}

	(Vector3 Position, string ItemId)? NearestSpot() => VotvShared.NearestDigSpot?.Invoke( Player.EyePosition, DetectRange );

	float detectTimer, detectPower;
	bool detectHasTarget;

	void Ping()
	{
		sinceSwing = 0;
		nextBeep = 0;
		detectTimer = 0;
	}

	/// <summary>
	/// M1 comp_metalDetector: 0.25 s scan timer, 2500 cm (25 m) sphere, directional powr = (1 - clamp(dist/2500)) * sqrt(max(0, dot(dir, toItem))),
	/// beep interval lerp(1.0, 0.05, powr^4), pitch lerp(1.0, 1.5, powr^2), no-target pitch 0.8, no distance readout.
	/// </summary>
	void UpdateDetector()
	{
		if ( Item?.Kind != VotvItemKind.MetalDetector || !system.IsVotvMode || !Player.IsValid() || system.Movement.Seated ) return;
		status = "Metal Detector";
		if ( (detectTimer -= Time.Delta) <= 0 )
		{
			detectTimer = .25f;
			if ( NearestSpot() is { } spot )
			{
				var origin = Player.EyePosition;
				var delta = spot.Position - origin;
				var distance = delta.Length;
				var dot = distance > .001f ? MathF.Max( 0f, Vector3.Dot( Player.EyeTransform.Forward, delta / distance ) ) : 1f;
				detectPower = (1f - Math.Clamp( distance / DetectRange, 0f, 1f )) * MathF.Sqrt( dot );
				detectHasTarget = detectPower > .01f;
			}
			else
			{
				detectPower = 0f;
				detectHasTarget = false;
			}
		}
		var p2 = detectPower * detectPower;
		var interval = detectHasTarget ? MathX.Lerp( 1.0f, .05f, p2 * p2 ) : 1.0f;
		if ( nextBeep > interval ) nextBeep = interval;
		if ( !(nextBeep <= 0) ) return;
		nextBeep = interval;
		var pitch = detectHasTarget ? MathX.Lerp( 1.0f, 1.5f, p2 ) : .8f;
		VotvAudio.Play( BeepSound, Player.EyePosition + Player.EyeTransform.Forward * 24, .5f, pitch, 300 );
	}

	/// <summary>LMB with the roll: the host swaps the aimed pile for a filled bag. shortcut: the roll never runs out (VotV's holds 12).</summary>
	void BagPile()
	{
		if ( !Swing( .6f ) || !Player.IsValid() ) return;
		var hit = Aim( DigReach );
		var pile = hit.Hit ? hit.GameObject?.GetComponentInParent<VotvGarbagePile>() : null;
		if ( !pile.IsValid() ) { system.Toast( "Aim at a trash pile to bag it up." ); return; }
		if ( VotvWorldSync.Find( Scene ) is not { } sync ) { system.Toast( "Only a VotV map can bag trash." ); return; }
		sync.RequestBag( pile.GameObject.Id );
	}

	/// <summary>One wipe of the grime under the crosshair; <paramref name="pressed"/> explains a miss.</summary>
	void Scrub( bool pressed )
	{
		if ( !Player.IsValid() || !Swing( ScrubInterval ) ) return;
		var hit = Aim( ScrubReach );
		var grime = hit.Hit ? GrimeAt( hit.HitPosition ) : null;
		if ( !grime.IsValid() )
		{
			if ( pressed ) system.Toast( "Nothing to scrub here." );
			return;
		}
		if ( VotvWorldSync.Find( Scene ) is not { } sync ) { system.Toast( "Only a VotV map can be scrubbed." ); return; }
		VotvAudio.PlayNetworked( ScrubSound + Game.Random.Int( 1, 8 ), hit.HitPosition, .6f, 1.2f );
		sync.RequestScrub( grime.GameObject.Id, hit.HitPosition );
	}

	/// <summary>
	/// VotV's grime_C family (BuildDecals names each decal after its actor) and the level's plain grime decals. Cracks are
	/// damage, not dirt; posters, murals and graffiti stay.
	/// </summary>
	internal static bool IsGrime( VotvDecal decal )
	{
		if ( !decal.IsValid() ) return false;
		var name = decal.GameObject.Name;
		var texture = decal.TextureUrl ?? "";
		if ( name.Contains( "crack", StringComparison.OrdinalIgnoreCase ) || texture.Contains( "/cracks/", StringComparison.OrdinalIgnoreCase ) ) return false;
		return name.StartsWith( "Decal grime", StringComparison.OrdinalIgnoreCase ) || name.StartsWith( "Decal grunge", StringComparison.OrdinalIgnoreCase )
			|| (name.StartsWith( "Decal DecalActor", StringComparison.Ordinal ) && texture.Contains( "/decals/grime/", StringComparison.OrdinalIgnoreCase ));
	}

	/// <summary>Whether <paramref name="point"/> lies in the decal's projection box (with a little slack in depth).</summary>
	internal static bool Covers( VotvDecal decal, Vector3 point )
	{
		var local = decal.WorldTransform.PointToLocal( point );
		return MathF.Abs( local.x ) <= decal.Depth / 2 + 2 && MathF.Abs( local.y ) <= decal.Size.x / 2 && MathF.Abs( local.z ) <= decal.Size.y / 2;
	}

	/// <summary>The grime covering a point; where several overlap, the smallest first.</summary>
	VotvDecal GrimeAt( Vector3 point ) => VotvDecal.Live.Where( d => d.IsValid() && d.Scene == Scene && IsGrime( d ) && Covers( d, point ) )
		.OrderBy( d => d.Size.x * d.Size.y ).FirstOrDefault();

	public void ToggleHandLight()
	{
		if ( handLight.IsValid() )
		{
			handLight.Destroy();
			handLight = null;
		}
		else handLight = VotvMovement.Spot( "VotV hand light", new Color( 1f, .98f, .9f ) * 6, 1500, 22 );
		if ( Player.IsValid() ) VotvShared.Play( "light_switch", Player.EyePosition );
	}

	public void Eat( VotvItem item )
	{
		if ( !system.IsVotvMode || !Player.IsValid() || sinceBite < .4f ) return;
		if ( VotvSurvival.Medical( item.PropId, item.ActorClass ) != null )
		{
			sinceBite = 0;
			system.Survival.Heal( item );
			return;
		}
		var eye = Player.EyeTransform;
		var front = new Transform( eye.Position + eye.Forward * 30 + Vector3.Down * 10, Rotation.FromYaw( eye.Rotation.Yaw() ) );
		if ( Mre( item.Token, item.ActorClass ) is { } odds )
		{
			sinceBite = 0;
			system.Inventory.Consume( item );
			Unpack( odds, front, Player.Velocity );
			return;
		}
		// The collected prop keeps its opened and temperature state.
		var meta = item.Stashed.IsValid() ? item.Stashed.GetComponent<VotvPropMeta>( true ) : null;
		var pack = VotvSurvival.IsShrimpPack( item.PropId, item.ActorClass );
		// VotvSurvival takes one bite per press and may refuse.
		if ( !pack && !system.Survival.Eat( item.Token, item.DisplayName, meta, item.ActorClass ) ) return;
		sinceBite = 0;
		if ( item.UsesLeft <= 0 ) item.UsesLeft = VotvSurvival.BitesFor( item.Token, item.DisplayName, item.ActorClass );
		item.UsesLeft--;
		if ( meta.IsValid() ) meta.UsesLeft = item.UsesLeft;
		if ( item.UsesLeft > 0 ) system.Inventory.ReportUse( item );
		if ( pack ) SpawnShrimp( front.Position, front.Rotation );
		if ( item.UsesLeft <= 0 )
		{
			var trash = pack ? "shrimp_e" : VotvSurvival.TrashFor( item.Token, item.ActorClass );
			system.Inventory.Consume( item );
			SpawnTrash( trash, front.Position );
			system.Toast( pack ? "That was the last shrimp." : $"You finished {item.DisplayName}." );
		}
		else system.Toast( pack ? $"You took a shrimp ({item.UsesLeft} left)." : $"Ate {item.DisplayName} ({item.UsesLeft} left)." );
	}

	/// <summary>
	/// Takes a single bite directly from a food prop resting in the world (removing it only on the last), or one shrimp
	/// out of a shrimp pack.
	/// </summary>
	public void EatWorld( GameObject go )
	{
		if ( !system.IsVotvMode || !Player.IsValid() || !go.IsValid() || sinceBite < .4f ) return;
		var meta = VotvInventory.EnsureMeta( go );
		var token = string.IsNullOrEmpty( meta.PropId ) ? meta.DisplayName : meta.PropId;
		var name = string.IsNullOrWhiteSpace( meta.DisplayName ) ? VotvInventory.Name( go ) : meta.DisplayName;
		if ( Mre( token, meta.ActorClass ) is { } odds )
		{
			sinceBite = 0;
			var at = go.WorldTransform;
			RemoveWorld( go );
			Unpack( odds, at, Vector3.Zero );
			return;
		}
		var pack = VotvSurvival.IsShrimpPack( meta.PropId, meta.ActorClass );
		if ( !pack && !system.Survival.Eat( token, name, meta, null ) ) return;
		sinceBite = 0;
		if ( meta.UsesLeft <= 0 ) meta.UsesLeft = VotvSurvival.BitesFor( token, name, meta.ActorClass );
		meta.UsesLeft--;
		var above = go.WorldPosition + Vector3.Up * 8;
		if ( pack ) SpawnShrimp( above, go.WorldRotation );
		if ( meta.UsesLeft <= 0 )
		{
			var trash = pack ? "shrimp_e" : VotvSurvival.TrashFor( token, meta.ActorClass );
			RemoveWorld( go );
			SpawnTrash( trash, above );
			system.Toast( pack ? "That was the last shrimp." : $"You finished {name}." );
		}
		else
		{
			VotvWorldSync.SendFood( meta );
			system.Toast( pack ? $"You took a shrimp ({meta.UsesLeft} left)." : $"Ate {name} ({meta.UsesLeft} left)." );
		}
	}

	// ---------------------------------------------------------------- opening, unpacking, leftovers

	/// <summary>openBottle, the pizza box, or prop_cannedFood's "Use tool to open".</summary>
	public void OpenFood( GameObject go )
	{
		if ( !system.IsVotvMode || !Player.IsValid() || !go.IsValid() ) return;
		var meta = VotvInventory.EnsureMeta( go );
		var family = VotvSurvival.Family( meta.PropId, meta.ActorClass );
		if ( family == "can" && !system.Inventory.Carried.Any( OpensCans ) )
		{
			system.Toast( "Cannot open. Carry a crowbar, knife, wrench, hammer or screwdriver." );
			return;
		}
		meta.Opened = true;
		VotvWorldSync.SendFood( meta );
		VotvAudio.PlayNetworked( family == "can" ? ScrapeSound : "pickup", go.WorldPosition, .8f );
		system.Toast( family switch { "can" => "You opened the can.", "pizza" => "You opened the box.", _ => "You opened the bottle." } );
	}

	static bool OpensCans( VotvItem item ) => item.Kind is VotvItemKind.Crowbar or VotvItemKind.Wrench or VotvItemKind.Hammer
		|| new[] { "knife", "screwdriver", "canopener" }.Any( w =>
			$"{item.PropId} {item.ActorClass} {item.DisplayName}".Contains( w, StringComparison.OrdinalIgnoreCase ) );

	/// <summary>Takes a prop that has been used up out of the world for everyone.</summary>
	internal void RemoveWorld( GameObject go )
	{
		var sync = VotvWorldSync.Find( system.Scene );
		if ( sync.IsValid() ) sync.RequestDiscardWorld( go.Id );
		else if ( Networking.IsHost ) go.Destroy();
	}

	void SpawnItem( VotvItem item, Vector3 position, Rotation rotation, Vector3 velocity )
	{
		if ( VotvWorldSync.Find( system.Scene ) is { } sync ) sync.RequestLooseOutput( VotvWorldSync.Pack( item ), position, rotation, velocity );
		else if ( Networking.IsHost || !Networking.IsActive ) VotvInventory.Spawn( item, position, rotation, velocity );
	}

	/// <summary>The empty wrapper, bottle, can or box left after the last bite.</summary>
	void SpawnTrash( string id, Vector3 position )
	{
		if ( id == null ) return;
		var soda = id == "sn_soda_0";
		// list_props "sn_soda_0" is a full Fan'C, so its can is carried as the empty-can row: still empty after a trip
		// through a container.
		var item = VotvItem.FromName( soda ? "g3_can_0" : id );
		if ( soda )
		{
			item.DisplayName = "Empty soda can";
			item.ModelPath = VotvShared.ResolvePropId?.Invoke( id )?.ModelUrl ?? item.ModelPath;
		}
		if ( item.ModelPath == null ) return;
		// Several of these rows sit in the food tab; a wrapper isn't food.
		item.Kind = VotvItemKind.Generic;
		SpawnItem( item, position, Rotation.FromYaw( Random.Shared.Float( 0, 360 ) ), Vector3.Up * 20 );
	}

	void SpawnShrimp( Vector3 position, Rotation rotation )
	{
		var item = VotvItem.FromName( "shrimp_s" );
		item.Kind = VotvItemKind.Food;
		SpawnItem( item, position, rotation, Vector3.Up * 40 + Vector3.Random.WithZ( 0 ) * 30 );
	}

	/// <summary>prop_medkit_pack's "Unpack" drop list.</summary>
	static readonly (string Id, int Count, VotvItemKind Kind)[] MedkitContents =
	{
		("bandage_p", 1, VotvItemKind.Medkit), ("pills_b", 2, VotvItemKind.Medkit), ("pills_bt_0", 2, VotvItemKind.Medkit),
		("pills_bt_1", 4, VotvItemKind.Medkit), ("sn_soda_5", 1, VotvItemKind.Food), ("mrefood_0", 1, VotvItemKind.Food)
	};

	internal bool UnpackMedkit( VotvItem item )
	{
		if ( !system.IsVotvMode || !Player.IsValid() || system.Survival.Busy ) return false;
		var eye = Player.EyeTransform;
		system.Inventory.Consume( item );
		UnpackMedkit( eye.Position + eye.Forward * 30 + Vector3.Down * 10 );
		return true;
	}

	internal bool UnpackMedkit( GameObject go )
	{
		if ( !system.IsVotvMode || !Player.IsValid() || system.Survival.Busy ) return false;
		var at = go.WorldPosition;
		RemoveWorld( go );
		UnpackMedkit( at + Vector3.Up * 6 );
		return true;
	}

	void UnpackMedkit( Vector3 at )
	{
		VotvAudio.PlayNetworked( "pickup", at, .9f );
		var index = 0;
		foreach ( var (id, count, kind) in MedkitContents )
			for ( var i = 0; i < count; i++, index++ )
			{
				var item = VotvItem.FromName( id );
				item.Kind = kind;
				// Rows of a few, so they don't spawn inside each other.
				var position = at + new Vector3( (index % 4 - 1.5f) * 7, (index / 4 - 1) * 7, index / 4 * 3 );
				SpawnItem( item, position, Rotation.FromYaw( Random.Shared.Float( 0, 360 ) ), Vector3.Up * 20 );
			}
		system.Toast( "You unpacked the first aid kit." );
	}

	// ---------------------------------------------------------------- MREs and cigarettes

	/// <summary>prop_food_mre.spawn: each entry rolls in at weight * 0.9 (mrefood_4, the crackers, is in twice).</summary>
	static readonly (string Id, float Weight)[] MrePool =
	{
		("mrefood_0", .7f), ("mrefood_2", .55f), ("mrefood_4", 1), ("mrefood_4", 1), ("mrefood_5", .35f), ("mrefood_6", .5f), ("mre_jerky", .15f)
	};

	/// <summary>
	/// An MRE's (poisonChance, cockroachChance), or null for anything else: 0 for a plain one; prop_food_mrePoison_small/
	/// med/big 0.25/0.5/0.8 and prop_food_mreInfested_small/med/big 0.25/0.5/1, by catalog id (mre_poison_N) or class.
	/// </summary>
	internal static (float Poison, float Roach)? Mre( string id, string cls )
	{
		id ??= "";
		cls ??= "";
		var text = $"{id} {cls}".ToLowerInvariant();
		var size = text.Contains( "big" ) || id.EndsWith( "_2" ) ? 2 : text.Contains( "med" ) || id.EndsWith( "_1" ) ? 1 : 0;
		if ( text.Contains( "mre_poison" ) || text.Contains( "mrepoison" ) ) return (new[] { .25f, .5f, .8f }[size], 0);
		if ( text.Contains( "mre_infested" ) || text.Contains( "mreinfested" ) ) return (0, new[] { .25f, .5f, 1f }[size]);
		return id.Equals( "mre", StringComparison.OrdinalIgnoreCase ) || cls.Equals( "prop_food_mre_C", StringComparison.OrdinalIgnoreCase ) ? (0, 0) : null;
	}

	/// <summary>
	/// Opens an MRE at <paramref name="at"/> as prop_food_mre does: mreopen_Cue, then each pool entry it rolls lands as a
	/// real catalog food (multi-bite, pickable). A poisoned roll (poisonChance) poisons that item (VotV: poison_delay
	/// 10-15 s, poison_strength 4-6); cockroaches (cockroachChance, less likely after each) take a bite out of it.
	/// shortcut: no cockroach NPCs or slime puddle yet; the lost bite and a toast stand in.
	/// </summary>
	void Unpack( (float Poison, float Roach) odds, Transform at, Vector3 velocity )
	{
		VotvAudio.PlayNetworked( $"/Game/audio/effects/mreopen-0{Random.Shared.Next( 1, 5 )}", at.Position, .9f );
		var roach = odds.Roach;
		var count = 0;
		var bad = false;
		foreach ( var (id, weight) in MrePool )
		{
			if ( Random.Shared.Float( 0, 1 ) >= weight * .9f ) continue;
			var item = VotvItem.FromName( id );
			item.Kind = VotvItemKind.Food;
			if ( Random.Shared.Float( 0, 1 ) < odds.Poison ) { item.DisplayName += " (poisoned)"; bad = true; }
			if ( Random.Shared.Float( 0, 1 ) < roach )
			{
				item.UsesLeft = Math.Max( 1, VotvSurvival.BitesFor( id, item.DisplayName ) - 1 );
				roach -= Random.Shared.Float( .5f, 1 );
				bad = true;
			}
			var offset = new Vector3( Random.Shared.Float( -9, 9 ), Random.Shared.Float( -10, 10 ), 4 + Random.Shared.Float( -3, 3 ) ) * UnrealSpace.Scale;
			var position = at.Position + at.Rotation * offset;
			var rotation = at.Rotation * Rotation.FromYaw( Random.Shared.Float( 0, 360 ) );
			var push = velocity + Vector3.Up * 40 + Vector3.Random.WithZ( 0 ) * 30;
			SpawnItem( item, position, rotation, push );
			count++;
		}
		system.Toast( count == 0 ? "The MRE was empty. Robbed!" : count == MrePool.Length ? "Jackpot! A full MRE."
			: bad ? $"You unpacked the MRE ({count} items). Something smells off..." : $"You unpacked the MRE ({count} items)." );
	}

	/// <summary>LMB with a cigarette, cigar or pack: one drag; the first one lights it and the last finishes it.</summary>
	void Smoke( VotvItem item )
	{
		if ( !Swing( 1.2f ) ) return;
		var fresh = item.UsesLeft <= 0;
		if ( fresh ) item.UsesLeft = VotvEffects.PuffsFor( item );
		system.Effects.Puff( fresh );
		item.UsesLeft--;
		if ( item.Stashed.IsValid() && item.Stashed.GetComponent<VotvPropMeta>() is { } meta ) meta.UsesLeft = item.UsesLeft;
		if ( item.UsesLeft > 0 ) { system.Inventory.ReportUse( item ); return; }
		system.Inventory.Consume( item );
		system.Toast( $"You finished the {item.DisplayName.ToLowerInvariant()}." );
	}

	// ---------------------------------------------------------------- melee on breakables

	/// <summary>
	/// A melee hit on a <see cref="VotvBreakable"/> (crates, barrels, planks, vents, the basement secret wall): its tool
	/// (<see cref="VotvBreakable.OpensWith"/>) opens it in one go, anything else takes <paramref name="damage"/>.
	/// </summary>
	bool Whack( SceneTraceResult hit, float damage )
	{
		var go = hit.Collider?.GameObject ?? hit.GameObject;
		if ( !hit.Hit || go is null ) return false;
		if ( go.Components.Get<VotvExplosive>( FindMode.EverythingInSelfAndAncestors ) is { } explosive )
		{
			if ( Networking.IsHost ) explosive.Damage( damage );
			else RequestMeleeImpulse( go, 0, damage );
			return true;
		}
		if ( go.Components.Get<VotvBreakable>( FindMode.EverythingInSelfAndAncestors ) is not { Broken: false } breakable ) return false;
		if ( breakable.OpensWith != VotvItemKind.Generic && breakable.OpensWith == Item?.Kind ) OpenBreakable( breakable, hit.HitPosition );
		else breakable.RequestDamage( damage, hit.HitPosition );
		return true;
	}

	/// <summary>Pries a plank off with the crowbar or unscrews a vent with the wrench (E or LMB with that tool in hand).</summary>
	public void Open( VotvBreakable breakable, Vector3 at )
	{
		if ( !breakable.IsValid() || breakable.Broken ) return;
		StartSwing( .42f );
		PlaySwingWhoosh();
		OpenBreakable( breakable, at );
	}

	void OpenBreakable( VotvBreakable breakable, Vector3 at )
	{
		VotvAudio.PlayNetworked( breakable.OpensWith == VotvItemKind.Wrench ? ScrapeSound : PrySound, at, .8f );
		breakable.RequestDamage( MathF.Min( 1000, breakable.Health * breakable.DamageResistance ), at );
		system.Toast( breakable.OpensWith == VotvItemKind.Wrench ? "You unscrew the vent." : "You pry it loose." );
	}

	SceneTraceResult Aim( float reach ) => Scene.Trace.Ray( Player.EyePosition, Player.EyePosition + Player.EyeTransform.Forward * reach )
		.IgnoreGameObjectHierarchy( Player.GameObject ).Run();

	// ---------------------------------------------------------------- wrench, crowbar, module

	void StartSwing( float duration, float hitAt = 0f, Action onHit = null )
	{
		sinceSwing = 0;
		swingDuration = duration;
		swingHitAt = hitAt;
		swingHitTime = 0;
		swingConnected = false;
		swingImpact = onHit;
	}

	bool Swing( float cooldown )
	{
		if ( sinceSwing < cooldown ) return false;
		StartSwing( cooldown );
		return true;
	}

	void StartMelee( float duration, float strike, Action impact, float pitch = 1f )
	{
		if ( sinceSwing < (swingConnected ? swingHitTime + Hitstop + swingDuration - swingHitAt : swingDuration) ) return;
		swingSlash = !swingSlash;
		StartSwing( duration, duration * strike, impact );
		PlaySwingWhoosh( .7f, pitch );
		AddPunch( -5f, swingSlash ? 3f : -3f, 0 );
	}

	void ConnectSwing( SceneTraceResult hit )
	{
		if ( !hit.Hit ) return;
		ConnectSwing();
		var target = hit.Collider?.GameObject ?? hit.GameObject;
		var surfacePath = hit.Surface?.ResourcePath;
		if ( string.IsNullOrEmpty( surfacePath ) || surfacePath == "surfaces/default.surface" )
			surfacePath = ImpactMaterial( hit ) is { } material && material != "concrete" ? $"surfaces/{material}.surface" : "";
		PlayMeleeContact( target, hit.HitPosition, hit.Normal, Player.EyeTransform.Forward, surfacePath );
		if ( Networking.IsActive && Connection.Local is { } local && VotvWorldSync.Find( Scene ) is { } sync )
		{
			using ( Rpc.FilterExclude( local ) )
				sync.MeleeContact( target?.Id ?? Guid.Empty, hit.HitPosition, hit.Normal, surfacePath );
		}
	}

	internal static void PlayMeleeContact( GameObject target, Vector3 point, Vector3 normal, Vector3 direction, string path )
	{
		if ( Application.IsDedicatedServer ) return;

		// Resolve installed surfaces only. The default supplies dust and a decal for unclassified meshes.
		var surface = path is { Length: > 0 and <= 96 } && path.StartsWith( "surfaces/", StringComparison.Ordinal )
			&& path.EndsWith( ".surface", StringComparison.Ordinal ) && !path.Contains( "..", StringComparison.Ordinal ) && !path.Contains( '\\' )
			? ResourceLibrary.Get<Surface>( path ) : null;
		var impactSurface = surface ?? ResourceLibrary.Get<Surface>( "surfaces/default.surface" );
		if ( target.IsValid() && impactSurface is not null )
			BaseCombatWeapon.ImpactPrefab( target, impactSurface, point, normal, direction );

		var volume = VotvSettings.EffectiveEffects * .9f;
		if ( volume <= .001f ) return;
		var sound = surface?.SoundCollection.ImpactHard ?? surface?.GetBaseSurface()?.SoundCollection.ImpactHard
			?? ResourceLibrary.Get<SoundEvent>( "sounds/impacts/melee/impact-melee-concrete.sound" );
		if ( sound is not null && Sound.Play( sound, point ) is { } handle )
			handle.Volume *= volume;
	}

	void ConnectSwing()
	{
		swingConnected = true;
		swingHitTime = sinceSwing;
		AddPunch( 36f, swingSlash ? -16f : 16f, swingSlash ? -26f : 26f );
	}

	void PlaySwingWhoosh( float volume = .55f, float pitch = 1f )
	{
		var path = SwingSounds[Random.Shared.Next( SwingSounds.Length )];
		VotvAudio.PlayNetworked( path, Player.EyePosition + Player.EyeTransform.Forward * 24, volume, pitch * Random.Shared.Float( .93f, 1.07f ) );
	}

	static string ImpactMaterial( SceneTraceResult hit )
	{
		var go = hit.Collider?.GameObject ?? hit.GameObject;
		var name = (go?.Name ?? "") + " " + (go?.GetComponentInParent<VotvPropMeta>()?.PropId ?? "") + " " + (VotvInventory.ModelOf( go )?.ResourcePath ?? "");
		if ( name.Contains( "wood", StringComparison.OrdinalIgnoreCase ) || name.Contains( "crate", StringComparison.OrdinalIgnoreCase )
			|| name.Contains( "plank", StringComparison.OrdinalIgnoreCase ) || name.Contains( "box", StringComparison.OrdinalIgnoreCase )
			|| name.Contains( "table", StringComparison.OrdinalIgnoreCase ) || name.Contains( "chair", StringComparison.OrdinalIgnoreCase )
			|| name.Contains( "tree", StringComparison.OrdinalIgnoreCase ) )
			return "wood";
		if ( name.Contains( "concrete", StringComparison.OrdinalIgnoreCase ) || name.Contains( "wall", StringComparison.OrdinalIgnoreCase )
			|| name.Contains( "floor", StringComparison.OrdinalIgnoreCase ) || name.Contains( "stone", StringComparison.OrdinalIgnoreCase )
			|| name.Contains( "rock", StringComparison.OrdinalIgnoreCase ) || name.Contains( "base", StringComparison.OrdinalIgnoreCase ) )
			return "concrete";
		if ( name.Contains( "glass", StringComparison.OrdinalIgnoreCase ) || name.Contains( "window", StringComparison.OrdinalIgnoreCase ) )
			return "glass";
		if ( name.Contains( "terrain", StringComparison.OrdinalIgnoreCase ) || name.Contains( "dirt", StringComparison.OrdinalIgnoreCase ) )
			return "dirt";
		return BodyOf( hit ).IsValid() ? "metal" : "concrete";
	}

	static (float Damage, float Force) MeleeStats( VotvItem item )
	{
		var id = ((item?.PropId ?? "") + " " + (item?.ActorClass ?? "") + " " + (item?.DisplayName ?? "")).ToLowerInvariant();
		if ( id.Contains( "pickaxe" ) ) return (15f, 1000f);
		if ( id.Contains( "axe" ) ) return (12f, 2000f);
		if ( id.Contains( "crowbar" ) ) return (CrowbarDamage, 2500f);
		if ( id.Contains( "hammer" ) || id.Contains( "tool_h" ) ) return (HammerDamage, 500f);
		if ( id.Contains( "shovel" ) ) return (ShovelDamage, 10000f);
		if ( id.Contains( "knife" ) ) return (5f, 500f);
		if ( id.Contains( "pipe" ) ) return (8f, 2000f);
		if ( id.Contains( "wrench" ) || id.Contains( "tool_w" ) ) return (WrenchDamage, 500f);
		if ( id.Contains( "stick" ) ) return (1.5f, 3000f);
		if ( id.Contains( "rock" ) ) return (2f, 4000f);
		return (5f, 1000f);
	}

	Component.IPressable.Event PressEvent() => new() { Source = Player, Ray = Player.EyeTransform.ForwardRay };

	/// <summary>The first matching pressable along the aim, looking through triggers; widens once so bolts aren't fiddly.</summary>
	Component AimPressable( float reach, Func<Component, bool> accept )
	{
		var press = PressEvent();
		for ( var radius = 0f; radius <= 2; radius += 2 )
		{
			var hits = Scene.Trace.Ray( Player.EyePosition, Player.EyePosition + Player.EyeTransform.Forward * reach ).Radius( radius )
				.IgnoreGameObjectHierarchy( Player.GameObject ).HitTriggers().RunAll().OrderBy( h => h.Distance ).ToList();
			if ( VotvInteract.Hotspot( hits, press, accept ) is { } spot ) return spot.Control;
			foreach ( var hit in hits )
			{
				var go = hit.Collider?.GameObject ?? hit.GameObject;
				if ( !go.IsValid() ) continue;
				foreach ( var pressable in go.Components.GetAll<Component.IPressable>( FindMode.EnabledInSelf | FindMode.InAncestors ) )
					if ( pressable is Component component && accept( component ) && pressable.CanPress( press ) ) return component;
				if ( hit.Collider?.IsTrigger != true ) break;
			}
		}
		return null;
	}

	bool PressAimed( float reach, Func<Component, bool> accept )
	{
		if ( AimPressable( reach, accept ) is not { } component ) return false;
		((Component.IPressable)component).Press( PressEvent() );
		return true;
	}

	internal static Rigidbody BodyOf( SceneTraceResult hit )
	{
		var go = hit.Collider?.GameObject ?? hit.GameObject;
		return hit.Component as Rigidbody ?? (go.IsValid() ? go.GetComponentInParent<Rigidbody>() : null);
	}

	void UseWrench() => StartMelee( .38f, WorkStrike, ResolveWrench, 1.15f );

	void ResolveWrench()
	{
		var hit = Aim( WrenchReach );
		var nail = AimedNail( WrenchReach, hit, false );
		if ( RemoveNail( nail ) )
		{
			ConnectSwing();
			VotvAudio.PlayNetworked( ScrapeSound, hit.Hit ? hit.HitPosition : Player.EyePosition, .8f );
			system.Toast( "Nail unscrewed" );
			return;
		}
		// Seats are pressable too, but a wrench shouldn't sit you down.
		if ( PressAimed( WrenchReach, c => c is not BaseChair ) )
		{
			if ( hit.Hit ) ConnectSwing( hit );
			else ConnectSwing();
			return;
		}
		if ( !hit.Hit ) hit = AimMelee( WrenchReach );
		if ( !hit.Hit ) return;
		ConnectSwing( hit );
		if ( Whack( hit, WrenchDamage ) ) return;
		var go = hit.Collider?.GameObject ?? hit.GameObject;
		if ( go?.GetComponentInParent<VotvAtv>().IsValid() == true )
		{
			VotvAudio.PlayNetworked( ScrapeSound, hit.HitPosition );
			system.Toast( "ATV bolts tightened" );
			return;
		}
		Knock( hit, 80 );
	}

	static bool IsDoor( Component c ) => c.GetComponentInParent<VotvDoor>().IsValid()
		|| c.GameObject.Name.Contains( "door", StringComparison.OrdinalIgnoreCase )
		|| c.GetType().Name.Contains( "Door", StringComparison.Ordinal );

	void UseCrowbar() => StartMelee( .44f, SlashStrike, ResolveCrowbar );

	void ResolveCrowbar()
	{
		var hit = Aim( CrowbarReach );
		var nail = AimedNail( CrowbarReach, hit, true );
		var point = nail?.World ?? hit.HitPosition;
		if ( RemoveNail( nail ) )
		{
			if ( hit.Hit ) ConnectSwing( hit );
			else ConnectSwing();
			VotvAudio.PlayNetworked( PrySound, point, .85f );
			system.Toast( "Pried the nail loose" );
			return;
		}
		if ( PressAimed( CrowbarReach, IsDoor ) )
		{
			if ( hit.Hit ) ConnectSwing( hit );
			else ConnectSwing();
			VotvAudio.PlayNetworked( PrySound, hit.Hit ? hit.HitPosition : Player.EyePosition, .65f );
			return;
		}
		ResolveMeleeHit( CrowbarReach, CrowbarDamage, 2500f, crowbar: true );
	}

	void UseMeleeTool()
	{
		var (damage, force) = MeleeStats( Item );
		StartMelee( .48f, SlashStrike, () => ResolveMeleeHit( CrowbarReach, damage, force, crowbar: false ), .95f );
	}

	SceneTraceResult AimMelee( float reach ) => TraceMelee( Player, Player.EyePosition, Player.EyePosition + Player.EyeTransform.Forward * reach );

	internal static SceneTraceResult TraceMelee( PlayerController player, Vector3 from, Vector3 to )
	{
		var trace = player.Scene.Trace.Ray( from, to ).IgnoreGameObjectHierarchy( player.GameObject );
		var hit = trace.Run();
		return hit.Hit ? hit : trace.Radius( 8f ).Run();
	}

	void ResolveMeleeHit( float reach, float damage, float force, bool crowbar )
	{
		var hit = AimMelee( reach );
		if ( !hit.Hit ) return;

		ConnectSwing( hit );
		var struckObject = hit.Collider?.GameObject ?? hit.GameObject;
		Knock( hit, Math.Clamp( force * .08f, 80f, 240f ) );
		// Breakables keep their existing host damage path and tool-specific open rules.
		if ( Whack( hit, damage ) ) return;
		if ( crowbar && Breakable( hit ) is not null ) { HitCrate(); return; }
		if ( crowbar && !Networking.IsHost && !string.IsNullOrEmpty( struckObject?.GetComponentInParent<VotvPropMeta>()?.PropId ) )
			VotvWorldSync.Find( Scene )?.RequestSmash( Player.EyePosition, Player.EyePosition + Player.EyeTransform.Forward * reach );
	}

	void Knock( SceneTraceResult hit, float speed )
	{
		var body = BodyOf( hit );
		if ( !body.IsValid() || !body.MotionEnabled ) return;
		if ( body.IsProxy )
		{
			var target = hit.Collider?.GameObject ?? hit.GameObject;
			if ( target.IsValid() ) RequestMeleeImpulse( target, speed, 0 );
			return;
		}
		ApplyKnock( body, hit.HitPosition, Player.EyeTransform.Forward, speed );
	}

	void RequestMeleeImpulse( GameObject target, float speed, float explosiveDamage )
	{
		var from = Player.EyePosition;
		var reach = Item?.Kind switch
		{
			VotvItemKind.Hammer => HammerReach,
			VotvItemKind.Shovel => DigReach,
			VotvItemKind.Wrench => WrenchReach,
			_ => CrowbarReach
		};
		VotvWorldSync.Find( Scene )?.RequestMeleeImpulse( from, from + Player.EyeTransform.Forward * reach, target.Id, speed, explosiveDamage );
	}

	// Keep the torque from a glancing hit without punting heavy props across the room.
	internal static void ApplyKnock( Rigidbody body, Vector3 point, Vector3 forward, float speed )
	{
		VotvPhysicsAudio.Attach( body );
		body.Sleeping = false;
		body.ApplyImpulseAt( point, forward * speed * MathF.Min( body.Mass, 60 ) );
	}

	/// <summary>The wooden crate, box, plank or pallet that was hit, or null. Large bare scenery doesn't count.</summary>
	internal static GameObject Breakable( SceneTraceResult hit )
	{
		var go = hit.Collider?.GameObject ?? hit.GameObject;
		if ( !go.IsValid() || go is Scene ) return null;
		var meta = go.GetComponentInParent<VotvPropMeta>();
		var body = BodyOf( hit );
		var prop = meta.IsValid() || body.IsValid();
		var target = meta.IsValid() ? meta.GameObject : body.IsValid() ? body.GameObject : go;
		if ( target.GetComponentInParent<PlayerController>().IsValid() || target.GetComponentInParent<VotvAtv>().IsValid()
			|| target.GetComponentInParent<VotvComputer>().IsValid() || target.GetComponentInParent<VotvDoor>().IsValid() ) return null;
		// Bare scenery only offers its own model; searching children could name a whole building after one crate.
		var model = prop ? VotvInventory.ModelOf( target )
			: target.GetComponent<ModelRenderer>()?.Model ?? target.GetComponent<ModelCollider>()?.Model;
		string[] names = { target.Name, model?.ResourcePath, meta?.ActorClass, meta?.DisplayName };
		if ( !names.Any( n => n != null && !n.Contains( "powersupply", StringComparison.OrdinalIgnoreCase )
			&& CrateWords.Any( w => n.Contains( w, StringComparison.OrdinalIgnoreCase ) ) ) ) return null;
		if ( prop ) return target;
		if ( model is null ) return null;
		var size = model.Bounds.Size * target.WorldScale;
		return MathF.Max( MathF.Abs( size.x ), MathF.Max( MathF.Abs( size.y ), MathF.Abs( size.z ) ) ) < MaxBreakableSize ? target : null;
	}

	/// <summary>
	/// The host traces the same swing, counts hits and smashes the crate for everyone (VotvWorldSync.RequestSmash).
	/// Nails in it drop out on their own: <see cref="Update"/> removes nails whose prop is gone.
	/// </summary>
	void HitCrate()
	{
		if ( VotvWorldSync.Find( Scene ) is not { } sync ) { system.Toast( "Only a VotV map can break crates." ); return; }
		sync.RequestSmash( Player.EyePosition, Player.EyePosition + Player.EyeTransform.Forward * CrowbarReach );
	}

	void UseModule()
	{
		if ( !Swing( .35f ) ) return;
		// Matched by name so this doesn't depend on the slot component's code. Pressing may consume the held module.
		if ( !PressAimed( ModuleReach, c => c.GetType().Name == "VotvModuleSlot" ) )
			system.Toast( "Aim at a desk or radar module slot." );
	}

	// ---------------------------------------------------------------- hammer and nails

	bool Frozen( Rigidbody body ) => nails.Any( n => !n.Welded && n.Body == body );

	/// <summary>A body nails act on: loose, or only held still by our own nails.</summary>
	bool Nailable( Rigidbody body ) => body.IsValid() && !body.IsProxy && body.PhysicsBody.IsValid()
		&& !body.GameObject.GetComponentInParent<PlayerController>().IsValid() && (body.MotionEnabled || Frozen( body ));

	/// <summary>What the prop rests against within <see cref="NailDepth"/>: further along the aim, else straight into the face.</summary>
	bool Behind( Rigidbody prop, SceneTraceResult hit, out SceneTraceResult found )
	{
		foreach ( var direction in new[] { Player.EyeTransform.Forward, -hit.Normal } )
		{
			var others = Scene.Trace.Ray( hit.HitPosition, hit.HitPosition + direction * NailDepth )
				.IgnoreGameObjectHierarchy( Player.GameObject ).RunAll().OrderBy( h => h.Distance );
			foreach ( var other in others )
			{
				var go = other.Collider?.GameObject ?? other.GameObject;
				if ( !go.IsValid() || BodyOf( other ) == prop || go.GetComponentInParent<PlayerController>().IsValid() ) continue;
				found = other;
				return true;
			}
		}
		found = default;
		return false;
	}

	void UseHammer() => StartMelee( .45f, WorkStrike, ResolveHammer );

	void ResolveHammer()
	{
		var hit = Aim( HammerReach );
		var precise = hit.Hit;
		if ( !precise ) hit = AimMelee( HammerReach );
		if ( !hit.Hit ) return;

		ConnectSwing( hit );
		var body = BodyOf( hit );
		if ( !precise || !Nailable( body ) || body.GameObject.GetComponentInParent<VotvAtv>().IsValid() )
		{
			if ( !Whack( hit, HammerDamage ) ) Knock( hit, 95 );
			return;
		}
		if ( nails.Count >= MaxNails ) { system.Toast( "Out of nails. Pull some out first." ); return; }
		if ( !Behind( body, hit, out var behind ) )
		{
			if ( !Whack( hit, HammerDamage ) ) Knock( hit, 95 );
			system.Toast( "Nothing behind it to nail into." );
			return;
		}

		var other = BodyOf( behind );
		var weld = Nailable( other ) ? other : null;
		var nail = new Nail
		{
			Body = body,
			Weld = weld,
			Welded = weld is not null,
			Anchor = weld is not null ? weld.GameObject : behind.Collider?.GameObject ?? behind.GameObject,
			Point = body.WorldTransform.PointToLocal( hit.HitPosition ),
			Normal = body.WorldRotation.Inverse * hit.Normal,
			Pin = NailPin()
		};
		if ( weld is not null )
		{
			nail.Offset = weld.WorldTransform.PointToLocal( body.PhysicsBody.MassCenter );
			nail.Turn = weld.WorldRotation.Inverse * body.WorldRotation;
		}
		else
		{
			body.Velocity = Vector3.Zero;
			body.AngularVelocity = Vector3.Zero;
			body.MotionEnabled = false;
		}
		nails.Add( nail );
		PlacePinModel( nail );
		VotvAudio.PlayNetworked( NailSound, hit.HitPosition );
		system.Toast( "Nailed! (RMB or Crowbar to unnail)" );
	}

	/// <summary>RMB with the hammer: pulls the aimed nail. False if there was none.</summary>
	public bool Unnail()
	{
		var hit = Aim( HammerReach );
		var nail = AimedNail( HammerReach, hit, true );
		if ( nail == null ) return false;
		var point = nail.World;
		RemoveNail( nail );
		StartSwing( .38f );
		PlaySwingWhoosh();
		VotvAudio.PlayNetworked( PrySound, point );
		system.Toast( "Nail removed" );
		return true;
	}

	/// <summary>The nail whose pin is under the crosshair, else (with <paramref name="onProp"/>) one in the aimed prop.</summary>
	Nail AimedNail( float reach, SceneTraceResult hit, bool onProp )
	{
		var eye = Player.EyePosition;
		var forward = Player.EyeTransform.Forward;
		// Pins stand just proud of the surface; anything further behind the first hit is hidden.
		var limit = hit.Hit ? MathF.Min( reach, eye.Distance( hit.HitPosition ) + 3 ) : reach;
		Nail best = null;
		var closest = 2.5f;
		foreach ( var nail in nails )
		{
			if ( !nail.Alive ) continue;
			var along = Vector3.Dot( nail.World - eye, forward );
			var off = (eye + forward * along).Distance( nail.World );
			if ( along < 0 || along > limit || off > closest ) continue;
			best = nail;
			closest = off;
		}
		if ( best != null || !onProp || !hit.Hit ) return best;
		var body = BodyOf( hit );
		if ( !body.IsValid() ) return null;
		return nails.Where( n => n.Alive && (n.Body == body || n.Weld == body) ).OrderBy( n => n.World.Distance( hit.HitPosition ) ).FirstOrDefault();
	}

	bool RemoveNail( Nail nail )
	{
		if ( nail == null || !nails.Remove( nail ) ) return false;
		if ( nail.Pin.IsValid() ) nail.Pin.Destroy();
		// The last nail into scenery frees the prop (welds never froze it).
		if ( !nail.Welded && nail.Body.IsValid() && !Frozen( nail.Body ) )
		{
			nail.Body.MotionEnabled = true;
			nail.Body.Sleeping = false;
		}
		return true;
	}

	static GameObject NailPin()
	{
		var go = new GameObject( true, "VotV nail" ) { NetworkMode = NetworkMode.Never };
		var renderer = go.AddComponent<ModelRenderer>();
		renderer.Model = Model.Load( "models/dev/box.vmdl" );
		renderer.Tint = new Color( .22f, .22f, .25f );
		go.WorldScale = new Vector3( 3.2f, .6f, .6f ) / MathF.Max( 1, renderer.Model.Bounds.Size.x );
		return go;
	}

	/// <summary>The pin follows the prop without being parented to it, so it adds no collision or network object.</summary>
	static void PlacePinModel( Nail nail )
	{
		if ( !nail.Pin.IsValid() ) return;
		var normal = nail.Body.WorldRotation * nail.Normal;
		nail.Pin.WorldPosition = nail.World + normal * .5f;
		nail.Pin.WorldRotation = Rotation.LookAt( normal );
	}

	/// <summary>
	/// Drives the nailed prop's velocity back to its pose on the other body, split by mass. shortcut: a local velocity
	/// weld that sags under heavy loads; use an engine FixedJoint if welds need to be rigid or networked.
	/// </summary>
	void SimulateWeld( Nail nail )
	{
		Rigidbody a = nail.Body, b = nail.Weld;
		if ( a.IsProxy || b.IsProxy || !a.PhysicsBody.IsValid() || !b.PhysicsBody.IsValid() ) return;
		var inverseA = a.MotionEnabled ? 1 / MathF.Max( a.Mass, .1f ) : 0;
		var inverseB = b.MotionEnabled ? 1 / MathF.Max( b.Mass, .1f ) : 0;
		if ( inverseA + inverseB <= 0 ) return;
		var target = b.WorldTransform.PointToWorld( nail.Offset );
		var error = target - a.PhysicsBody.MassCenter;
		if ( error.Length > NailTear )
		{
			RemoveNail( nail );
			system.Toast( "A nail tore loose." );
			return;
		}
		var turn = b.WorldRotation * nail.Turn * a.WorldRotation.Inverse;
		var sign = turn.w < 0 ? -1 : 1;
		var axis = new Vector3( turn.x, turn.y, turn.z ) * sign;
		var angle = 2 * MathF.Atan2( axis.Length, turn.w * sign );
		if ( a.Sleeping && b.Sleeping && error.Length < .5f && angle < .02f ) return;
		var drive = b.GetVelocityAtPoint( target ) + (error * 15).ClampLength( 300 ) - a.Velocity;
		var spin = b.AngularVelocity + (axis.Normal * angle * 12).ClampLength( 12 ) - a.AngularVelocity;
		var share = inverseA / (inverseA + inverseB);
		a.Sleeping = false;
		b.Sleeping = false;
		a.Velocity += drive * share;
		a.AngularVelocity += spin * share;
		b.Velocity -= drive * (1 - share);
		b.AngularVelocity -= spin * (1 - share);
	}

	// ---------------------------------------------------------------- shovel

	void Dig() => StartMelee( .65f, WorkStrike, ResolveDig, .85f );

	void ResolveDig()
	{
		var hit = Aim( DigReach );
		if ( !hit.Hit )
		{
			hit = AimMelee( DigReach );
			if ( !hit.Hit ) return;
			ConnectSwing( hit );
			if ( !Whack( hit, ShovelDamage ) ) Knock( hit, 120 );
			return;
		}
		ConnectSwing( hit );
		if ( Whack( hit, ShovelDamage ) ) return;
		VotvAudio.PlayNetworked( "dig", hit.HitPosition );
		// A trash pile dug with a shovel loosens into a grabbable/tossable physics ball (prop_garbageClump).
		if ( hit.GameObject?.GetComponentInParent<VotvGarbagePile>() is { } pile )
		{
			VotvShared.ThawPile?.Invoke( pile.GameObject );
			system.Toast( "Loosened the trash pile — Grab (E / RMB) and toss it!" );
			return;
		}
		if ( BodyOf( hit ).IsValid() ) { Knock( hit, 120 ); system.Toast( "Nothing to dig there." ); return; }
		// Buried dirthole_item spots come first. A client's dig is done by the host, whose toast then replaces ours.
		if ( Networking.IsHost )
		{
			if ( VotvShared.DigAt?.Invoke( hit.HitPosition, SpotRadius ) is { } unearthed ) { system.Toast( unearthed ); return; }
		}
		else VotvWorldSync.Find( Scene )?.RequestDig( hit.HitPosition );
		if ( hit.Normal.z < .5f ) { system.Toast( "Nothing to dig there." ); return; }

		var mark = new GameObject( true, "Dug earth" ) { NetworkMode = NetworkMode.Never };
		var renderer = mark.AddComponent<ModelRenderer>();
		renderer.Model = Model.Load( "models/dev/sphere.vmdl" );
		renderer.Tint = new Color( .16f, .1f, .05f );
		renderer.RenderType = ModelRenderer.ShadowRenderType.Off;
		var size = MathF.Max( 1, renderer.Model.Bounds.Size.x );
		mark.WorldPosition = hit.HitPosition;
		mark.WorldRotation = Rotation.LookAt( hit.Normal ) * Rotation.FromPitch( 90 );
		mark.WorldScale = new Vector3( 24, 24, 3 ) / size;
		marks.Add( (mark, 60) );
		if ( marks.Count > MaxMarks )
		{
			if ( marks[0].Mark.IsValid() ) marks[0].Mark.Destroy();
			marks.RemoveAt( 0 );
		}

		// Anything lying low or half sunk around the hole comes up.
		var raised = 0;
		var nearby = Scene.FindInPhysics( new Sphere( hit.HitPosition, DigRadius ) )
			.Select( g => g.Components.Get<VotvPropMeta>( FindMode.EverythingInSelfAndAncestors )?.GameObject
				?? g.Components.Get<Rigidbody>( FindMode.EverythingInSelfAndAncestors )?.GameObject )
			.Where( g => g is not null ).Distinct()
			.Where( g => g.WorldPosition.Distance( hit.HitPosition ) < DigRadius && g.WorldPosition.z < hit.HitPosition.z + 6
				&& VotvInventory.CanCollect( g ) ).ToList();
		foreach ( var go in nearby )
		{
			if ( !Networking.IsHost ) break;
			var body = VotvInventory.MakeDynamic( go, go.GetComponent<VotvPropMeta>()?.Weight ?? 1 );
			if ( body.IsProxy ) continue;
			go.WorldPosition = go.WorldPosition.WithZ( hit.HitPosition.z + 14 );
			go.Transform.ClearInterpolation();
			body.Velocity = Vector3.Up * 90;
			body.Sleeping = false;
			raised++;
		}
		if ( raised > 0 ) { system.Toast( $"You dug up {raised} object{(raised == 1 ? "" : "s")}." ); return; }

		if ( !Networking.IsHost || Game.Random.Float() > .35f ) { system.Toast( "Just dirt." ); return; }
		string[] finds = { "Scrap metal", "Rock", "Old coin" };
		var find = finds[Game.Random.Int( 0, finds.Length - 1 )];
		system.Inventory.Items.Add( new VotvItem { DisplayName = find, Kind = VotvItemKind.Generic, Weight = .5f } );
		system.Toast( $"You found: {find}" );
	}

	// ---------------------------------------------------------------- hand

	/// <summary>Where the held end of a rope leaves the player.</summary>
	internal Vector3 HandPoint => Player.EyePosition + Player.EyeTransform.Rotation.Right * 10 - Player.EyeTransform.Rotation.Up * 12
		+ Player.EyeTransform.Forward * 14;

	// ---------------------------------------------------------------- string

	void PlacePin()
	{
		var hit = Aim( StringReach );
		if ( !hit.Hit ) return;
		var pin = Pin.At( hit );
		if ( pending is not { } first || !first.Alive )
		{
			CancelPin();
			pending = pin;
			pendingLine = Line( StringColor, .5f );
			VotvAudio.PlayNetworked( "rope", hit.HitPosition );
			system.Toast( "First end tied. LMB the second end, R cancels." );
			return;
		}
		var length = first.World.Distance( pin.World );
		if ( length > StringMaxLength ) { system.Toast( "The string isn't long enough." ); return; }
		if ( first.Object != null && first.Object == pin.Object ) { system.Toast( "Tie the other end to something else." ); return; }
		CancelPin();
		// Tied on every machine by the broadcast (here too); each one simulates the ends it owns.
		VotvWorldSync.Rope( Scene, first.Object, first.Point, pin.Object, pin.Point, MathF.Max( 4, length ) );
		VotvAudio.PlayNetworked( "rope", hit.HitPosition );
	}

	/// <summary>
	/// A rope tied by any player; ends on objects are in the object's space, else in world space. A hook tether has an
	/// <paramref name="id"/>, so it can be reeled and taken back.
	/// </summary>
	internal void AddRope( GameObject a, Vector3 pointA, GameObject b, Vector3 pointB, float length, Guid id = default )
	{
		var rope = new Rope { A = new Pin( a, pointA ), B = new Pin( b, pointB ), Length = length, Id = id };
		if ( !rope.A.Alive || !rope.B.Alive ) return;
		var tether = id != Guid.Empty;
		rope.Line = tether ? Line( VotvHook.CableColor, 1.1f ) : Line( StringColor, .5f );
		if ( tether ) (rope.HeadA, rope.HeadB) = (VotvHook.Head(), VotvHook.Head());
		ropes.Add( rope );
		if ( ropes.Count > MaxRopes ) RemoveRope( 0 );
	}

	/// <summary>Reels a hook tether to <paramref name="length"/>; zero or less takes it down.</summary>
	internal void SetTether( Guid id, float length )
	{
		var index = ropes.FindIndex( r => r.Id == id );
		if ( id == Guid.Empty || index < 0 ) return;
		if ( length <= 0 ) RemoveRope( index );
		else ropes[index].Length = length;
	}

	void CancelPin()
	{
		pending = null;
		if ( pendingLine.IsValid() ) pendingLine.Destroy();
		pendingLine = null;
	}

	void RemoveRope( int index )
	{
		if ( ropes[index].Line.IsValid() ) ropes[index].Line.Destroy();
		if ( ropes[index].HeadA.IsValid() ) ropes[index].HeadA.Destroy();
		if ( ropes[index].HeadB.IsValid() ) ropes[index].HeadB.Destroy();
		ropes.RemoveAt( index );
	}

	/// <summary>
	/// A one-sided distance limit solved with impulses. shortcut: simulated on this machine only, and each rope is
	/// solved once per tick, so long chains of ropes sag; use engine joints if ropes need to be networked or stiff.
	/// </summary>
	static void SimulateRope( Rope rope )
	{
		Vector3 a = rope.A.World, b = rope.B.World;
		var distance = a.Distance( b );
		if ( distance <= rope.Length || distance < .01f ) return;
		var along = (b - a) / distance;
		Rigidbody bodyA = rope.A.Body, bodyB = rope.B.Body;
		var inverse = (bodyA.IsValid() ? 1 / MathF.Max( bodyA.Mass, .1f ) : 0) + (bodyB.IsValid() ? 1 / MathF.Max( bodyB.Mass, .1f ) : 0);
		if ( inverse <= 0 || bodyA == bodyB ) return;
		var velocityA = bodyA.IsValid() ? bodyA.GetVelocityAtPoint( a ) : Vector3.Zero;
		var velocityB = bodyB.IsValid() ? bodyB.GetVelocityAtPoint( b ) : Vector3.Zero;
		var separating = Vector3.Dot( velocityB - velocityA, along ) + MathF.Min( (distance - rope.Length) * 8, 150 );
		if ( separating <= 0 ) return;
		// Off-centre impulses also spin the body, so apply part of the full-mass answer to stay stable.
		var impulse = along * (separating / inverse * .5f);
		if ( bodyA.IsValid() ) { bodyA.Sleeping = false; bodyA.ApplyImpulseAt( a, impulse ); }
		if ( bodyB.IsValid() ) { bodyB.Sleeping = false; bodyB.ApplyImpulseAt( b, -impulse ); }
	}

	// ---------------------------------------------------------------- lines and ticking

	internal static GameObject Line( Color color, float width )
	{
		var go = new GameObject( true, "VotV rope" ) { NetworkMode = NetworkMode.Never };
		var line = go.AddComponent<LineRenderer>();
		line.UseVectorPoints = true;
		line.VectorPoints = new List<Vector3>();
		line.Color = color;
		line.Width = width;
		line.CastShadows = false;
		line.Lighting = true;
		return go;
	}

	/// <summary>Draws from a to b, hanging by however much slack the rope has.</summary>
	internal static void Draw( GameObject go, Vector3 a, Vector3 b, float length )
	{
		var line = go.IsValid() ? go.GetComponent<LineRenderer>() : null;
		if ( !line.IsValid() ) return;
		var span = a.Distance( b );
		var sag = MathF.Sqrt( MathF.Max( 0, length * length - span * span ) ) * .4f;
		line.VectorPoints.Clear();
		for ( var i = 0; i <= 12; i++ )
		{
			var t = i / 12f;
			line.VectorPoints.Add( Vector3.Lerp( a, b, t ) + Vector3.Down * (sag * 4 * t * (1 - t)) );
		}
	}

	public void Update()
	{
		if ( swingImpact != null && sinceSwing >= swingHitAt )
		{
			var impact = swingImpact;
			swingImpact = null;
			if ( Player.IsValid() && system.IsVotvMode && !system.Movement.Seated && !system.Survival.Busy
				&& !system.Dream.Active && !system.Ragdoll.Active && !system.ModalOpen )
				impact();
		}
		UpdatePosterGhost();
		for ( var i = nails.Count - 1; i >= 0; i-- )
		{
			if ( !nails[i].Alive ) RemoveNail( nails[i] );
			else PlacePinModel( nails[i] );
		}
		for ( var i = ropes.Count - 1; i >= 0; i-- )
		{
			var rope = ropes[i];
			if ( !rope.A.Alive || !rope.B.Alive ) { RemoveRope( i ); continue; }
			Vector3 a = rope.A.World, b = rope.B.World;
			Draw( rope.Line, a, b, rope.Length );
			VotvHook.PlaceHead( rope.HeadA, a, a - b );
			VotvHook.PlaceHead( rope.HeadB, b, b - a );
		}
		hook.Update();
		status = system.IsVotvMode ? hook.Status : null;
		UpdateDetector();
		if ( pending is { } pin )
		{
			if ( !pin.Alive || !Player.IsValid() || Item?.Kind != VotvItemKind.String ) CancelPin();
			else Draw( pendingLine, pin.World, HandPoint, pin.World.Distance( HandPoint ) );
		}
		for ( var i = marks.Count - 1; i >= 0; i-- )
		{
			if ( !(marks[i].Ends <= 0) ) continue;
			if ( marks[i].Mark.IsValid() ) marks[i].Mark.Destroy();
			marks.RemoveAt( i );
		}
	}

	public void FixedUpdate()
	{
		hook.FixedUpdate();
		foreach ( var rope in ropes )
			if ( rope.A.Alive && rope.B.Alive ) SimulateRope( rope );
		// Backwards, since a torn nail removes itself.
		for ( var i = nails.Count - 1; i >= 0; i-- )
			if ( nails[i].Welded && nails[i].Alive ) SimulateWeld( nails[i] );
	}

	/// <summary>Everything this scene's tools put in the world.</summary>
	public void Clear()
	{
		Unequip();
		while ( ropes.Count > 0 ) RemoveRope( 0 );
		while ( nails.Count > 0 ) RemoveNail( nails[^1] );
		foreach ( var (mark, _) in marks )
			if ( mark.IsValid() ) mark.Destroy();
		marks.Clear();
	}
}
