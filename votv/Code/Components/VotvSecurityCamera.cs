using System;
using System.Collections.Generic;

namespace Votv;

#if VOTV_TRUSTED
public sealed partial class VotvSecurityCamera : Sandbox.Internal.IUpdateSubscriber { }
#endif

/// <summary>
/// A CCTV camera prop (prop_camera_bad / _C / _good / _ultra; docs/spec-cctv-towers-weather.md §1.2-1.4): a base with a head that
/// pans, tilts and zooms at 20 degrees per second toward the host's synced targets, a status LED, a flashlight and an IR mode.
/// The laptop's Cams tab shows its live feed through <see cref="AcquireFeed"/>, which costs nothing while nobody looks.
/// </summary>
/// <remarks>
/// shortcut: the IR post-process (ppmat_cam scanlines, colour quantise) isn't ported: the consumer tints the feed with
/// <see cref="FeedTint"/> and the laptop's scan-line brush supplies the lines. The cursed camera's 3 AM roll isn't here.
/// </remarks>
[Title( "VotV Security Camera" ), Category( "Voices of the Void" ), Icon( "videocam" )]
public sealed partial class VotvSecurityCamera : Component, Component.IPressable
{
	/// <summary>Resolution and capture interval per tier: bad 234x192 @ 8 fps, med 352x288 @ 12, good 704x576 @ 24 (audio), ultra 1408x1152 @ 120.</summary>
	public readonly record struct TierInfo( string Id, string Label, int Width, int Height, float Interval, bool SupportsAudio );

	public static readonly TierInfo[] Tiers =
	{
		new( "bad", "Camera [Bad]", 234, 192, .125f, false ),
		new( "med", "Camera [Med]", 352, 288, .083333f, false ),
		new( "good", "Camera [Good]", 704, 576, .041667f, true ),
		new( "ultra", "Camera [Ultra]", 1408, 1152, .008333f, false ),
	};

	const float Cm = UnrealSpace.Scale;
	/// <summary>The head's slew speed in degrees per second (yaw, pitch and FOV alike).</summary>
	const float Speed = 20;

#pragma warning disable CS0618, CS0108 // No generated Sync setter here (Query polling); Active deliberately shadows Component.Active (VotV's @active).
	/// <summary>bad / med / good / ultra; empty derives it from the prop's class.</summary>
	[Property, Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public string Tier { get; set; } = "";
	/// <summary>An existing head object to turn; otherwise a pivot at the head's offset is made (no mesh).</summary>
	[Property] public GameObject Head { get; set; }
	/// <summary>True when mounted on a Kerfur or Kerfur-Omega (no standalone base offset; press passes through to the robot).</summary>
	[Property] public bool AttachedToRobot { get; set; }

	public VotvKerfur Kerfur => GetComponentInParent<VotvKerfur>();
	public VotvKerfurOmega KerfurOmega => GetComponentInParent<VotvKerfurOmega>();
	public bool IsRobotCamera => Kerfur.IsValid() || KerfurOmega.IsValid();
	public bool RemoteControlActive => Kerfur?.RemoteControl == true || KerfurOmega?.RemoteControl == true;
	public float? RobotBattery => Kerfur.IsValid() ? Kerfur.Battery : null;

	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public string CamName { get; set; } = "";
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public bool Active { get; set; }
	/// <summary>Pan target, -90..90 degrees (clamp_X).</summary>
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public float Pan { get; set; }
	/// <summary>Tilt target, -89..45 degrees (clamp_Y).</summary>
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public float Tilt { get; set; }
	/// <summary>Zoom target as a horizontal FOV, 30..135 degrees (clamp_Z).</summary>
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public float ZoomFov { get; set; } = 135;
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public bool FlashlightOn { get; set; }
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public bool IrOn { get; set; }
#pragma warning restore CS0618, CS0108

	public TierInfo Info
	{
		get
		{
			foreach ( var t in Tiers ) if ( t.Id == Tier ) return t;
			return Tiers[0];
		}
	}

	public static IEnumerable<VotvSecurityCamera> All( Scene scene ) => scene.GetAllComponents<VotvSecurityCamera>();

	// the head's current (slewed) pose
	float curPan, curTilt, curFov = 135;
	GameObject pivot, mount;
	SpotLight spot;
	ModelRenderer led;
	PointLight ledLight;
	SoundHandle servo, zoom;

	protected override void OnStart()
	{
		if ( string.IsNullOrEmpty( Tier ) && Networking.IsHost )
		{
			var cls = GetComponent<VotvPropMeta>()?.ActorClass ?? GameObject.Name;
			Tier = cls.Contains( "ultra", StringComparison.OrdinalIgnoreCase ) ? "ultra" : cls.Contains( "good", StringComparison.OrdinalIgnoreCase ) ? "good"
				: cls.Contains( "camera_C", StringComparison.OrdinalIgnoreCase ) || cls.Contains( "camera_s", StringComparison.OrdinalIgnoreCase ) ? "med" : "bad";
		}
		// saveInit: CAM_0000, CAM_0001... by registration order (the first free index here).
		if ( Networking.IsHost && string.IsNullOrEmpty( CamName ) )
		{
			var taken = All( Scene ).Where( c => c != this ).Select( c => c.CamName ).ToHashSet();
			for ( var i = 0; ; i++ ) if ( !taken.Contains( $"CAM_{i:0000}" ) ) { CamName = $"CAM_{i:0000}"; break; }
		}
		(curPan, curTilt, curFov) = (Pan, Tilt, ZoomFov);

		if ( Head.IsValid() ) pivot = Head;
		else
		{
			// head at (23.671, 0, 9.344) cm from the base (or local origin when mounted on a Kerfur).
			pivot = new GameObject( GameObject, true, "CCTV head" ) { NetworkMode = NetworkMode.Never, LocalPosition = AttachedToRobot ? Vector3.Zero : new Vector3( 23.671f, 0, 9.344f ) * Cm };
			pivot.Tags.Add( "cctv-self" );
		}
		// cam: (20, 0, 9) cm in the head's frame (or local origin on a robot).
		mount = new GameObject( pivot, true, "CCTV lens" ) { NetworkMode = NetworkMode.Never, LocalPosition = AttachedToRobot ? Vector3.Zero : new Vector3( 20, 0, 9 ) * Cm };
		mount.Tags.Add( "cctv-self" );
		var lightObject = new GameObject( mount, true, "CCTV flashlight" ) { NetworkMode = NetworkMode.Never };
		spot = lightObject.AddComponent<SpotLight>();
		(spot.ConeOuter, spot.ConeInner, spot.Radius, spot.Shadows, spot.LightColor) = (85, 20, 3000 * Cm, false, new Color( 1f, .95f, .85f ) * 4);
		spot.Enabled = false;
		if ( !AttachedToRobot ) (led, ledLight) = VotvTransformer.Lamp( pivot, new Vector3( 18.824f, 0, 3.328f ) * Cm, .5f, radius: 9f );
	}

	protected override void OnDestroy()
	{
		servo?.Stop();
		zoom?.Stop();
		if ( feedSource == this ) ReleaseFeed();
	}

	public bool CanPress( Component.IPressable.Event e ) => !AttachedToRobot;

	public Component.IPressable.Tooltip? GetTooltip( Component.IPressable.Event e ) =>
		AttachedToRobot ? null : new( $"Camera: {CamName}", "videocam", $"{Info.Label}  ·  {(Active ? "active" : "off")}  ·  Use: {(Active ? "deactivate" : "activate")}" );

	public bool Press( Component.IPressable.Event e )
	{
		if ( AttachedToRobot || e.Source is not PlayerController { IsProxy: false } ) return false;
		RequestToggle( !Active, FlashlightOn, IrOn );
		return true;
	}

	protected override void OnUpdate()
	{
		if ( Scene.IsEditor || !pivot.IsValid() ) return;
		// move(): FInterpTo_Constant at 20 deg/s on yaw, pitch and FOV, with a servo loop while any of them is moving.
		var dt = Time.Delta;
		var (oldPan, oldTilt, oldFov) = (curPan, curTilt, curFov);
		curPan = curPan.Approach( Pan, Speed * dt );
		curTilt = curTilt.Approach( Tilt, Speed * dt );
		curFov = curFov.Approach( ZoomFov, Speed * dt );
		// UE yaw turns clockwise and pitch up is positive; s&box is the mirror image of both.
		pivot.LocalRotation = Rotation.From( -curTilt, -curPan, 0 );
		Servo( ref servo, "/Game/audio/effects/servoMotor_loop", 1.1f, curPan != oldPan || curTilt != oldTilt );
		Servo( ref zoom, "/Game/audio/effects/servoMotor2_loop", 1.5f, curFov != oldFov );

		if ( spot.IsValid() ) spot.Enabled = FlashlightOn;
		// upd(): red off, blue on, green while a laptop has it selected.
		var color = !Active ? new Color( 1f, .1f, .05f ) : feedSource == this ? new Color( .1f, 1f, .2f ) : new Color( .15f, .4f, 1f );
		if ( led.IsValid() ) led.Tint = color;
		if ( ledLight.IsValid() ) ledLight.LightColor = color * .65f;

		if ( feedSource == this ) FeedTick( dt );
	}

	void Servo( ref SoundHandle handle, string sound, float pitch, bool moving )
	{
		if ( !moving ) { handle?.Stop(); handle = null; return; }
		handle ??= VotvAudio.Loop( sound, mount.WorldPosition, .15f, 600 );
		if ( handle is null ) return;
		handle.Position = mount.WorldPosition;
		handle.Pitch = pitch;
	}

	// ---------------------------------------------------------------- live feed (one shared capture camera)

	static VotvSecurityCamera feedSource;
	static GameObject feedObject;
	static CameraComponent feedCamera;
	static Texture feedTexture;
	static RealTimeUntil feedLease;
	float sinceShot;

	/// <summary>The camera the laptop currently watches, or null.</summary>
	public static VotvSecurityCamera Watched => feedSource;

	/// <summary>IR shows green; the laptop multiplies its feed image by this.</summary>
	public Color FeedTint => IrOn ? new Color( .55f, 1f, .6f ) : Color.White;

	/// <summary>
	/// The render target the feed draws into, sized by the tier. Call it every frame while the Cams tab is showing and the player is
	/// within 200 cm of the laptop; the capture stops and everything is freed half a second after the last call, or on <see cref="ReleaseFeed"/>.
	/// </summary>
	public static Texture AcquireFeed( VotvSecurityCamera camera )
	{
		if ( !camera.IsValid() ) { ReleaseFeed(); return null; }
		var info = camera.Info;
		if ( feedSource != camera || feedTexture is null || feedTexture.Width != info.Width || feedTexture.Height != info.Height )
		{
			ReleaseFeed();
			feedSource = camera;
			feedTexture = Texture.CreateRenderTarget( "votv-cctv", ImageFormat.RGBA8888, new Vector2( info.Width, info.Height ) );
			camera.sinceShot = 999;
		}
		feedLease = .5f;
		return feedTexture;
	}

	/// <summary>Stops the feed and frees the shared capture camera and render target (zero cost afterwards).</summary>
	public static void ReleaseFeed()
	{
		feedSource = null;
		feedTexture?.Dispose();
		feedTexture = null;
		if ( feedObject.IsValid() ) feedObject.Destroy();
		(feedObject, feedCamera) = (null, null);
	}

	void FeedTick( float dt )
	{
		if ( feedLease <= 0 || feedTexture is null ) { ReleaseFeed(); return; }
		sinceShot += dt;
		if ( !Active || sinceShot < Info.Interval ) return;
		sinceShot = 0;
		if ( !feedCamera.IsValid() )
		{
			feedObject = new GameObject( true, "CCTV feed" ) { NetworkMode = NetworkMode.Never };
			feedCamera = feedObject.AddComponent<CameraComponent>();
			feedCamera.IsMainCamera = false;
			feedCamera.Enabled = false;
			feedCamera.FovAxis = CameraComponent.Axis.Horizontal;
			feedCamera.ZNear = 1 * Cm;
			feedCamera.RenderExcludeTags.Add( "cctv-self" );
		}
		feedObject.WorldTransform = new Transform( mount.WorldPosition, mount.WorldRotation );
		feedCamera.FieldOfView = curFov;
		var setup = new Sandbox.Rendering.ViewSetup();
		feedCamera.RenderToTexture( feedTexture, in setup );
	}

	// ---------------------------------------------------------------- host requests

#if VOTV_TRUSTED
	static readonly Attribute[] ToHost = { new Rpc.HostAttribute() };

	bool Relay( string method, Action resume, params object[] args )
	{
		var description = Game.TypeLibrary.GetType<VotvSecurityCamera>()?.GetMethod( method );
		if ( description == null ) return false;
		var wrapped = new WrappedMethod
		{
			Object = this, MethodIdentity = description.Identity, MethodName = method, TypeName = typeof( VotvSecurityCamera ).FullName,
			Attributes = ToHost, Resume = resume
		};
		__rpc_Wrapper( in wrapped, args );
		return true;
	}
#endif

	static bool Finite( params float[] values ) => values.All( float.IsFinite );

	/// <summary>addAngle: nudges the targets (the laptop sliders send deltas) and the host clamps them to X [-90, 90], Y [-89, 45], Z [30, 135].</summary>
	[Rpc.Host]
	public void RequestControl( float panDelta, float tiltDelta, float zoomDelta )
	{
#if VOTV_TRUSTED
		if ( Relay( nameof( RequestControl ), () => HostControl( panDelta, tiltDelta, zoomDelta ), panDelta, tiltDelta, zoomDelta ) ) return;
#endif
		HostControl( panDelta, tiltDelta, zoomDelta );
	}

	void HostControl( float panDelta, float tiltDelta, float zoomDelta )
	{
		if ( !Networking.IsHost || !Finite( panDelta, tiltDelta, zoomDelta ) ) return;
		Pan = Math.Clamp( Pan + panDelta, -90, 90 );
		Tilt = Math.Clamp( Tilt + tiltDelta, -89, 45 );
		ZoomFov = Math.Clamp( ZoomFov + zoomDelta, 30, 135 );
	}

	/// <summary>actionOptionIndex(8) and the laptop's flashlight / IR buttons.</summary>
	[Rpc.Host]
	public void RequestToggle( bool active, bool flashlight, bool ir )
	{
#if VOTV_TRUSTED
		if ( Relay( nameof( RequestToggle ), () => HostToggle( active, flashlight, ir ), active, flashlight, ir ) ) return;
#endif
		HostToggle( active, flashlight, ir );
	}

	void HostToggle( bool active, bool flashlight, bool ir )
	{
		if ( !Networking.IsHost ) return;
		var turnedOn = active && !Active;
		(Active, FlashlightOn, IrOn) = (active, flashlight, ir);
		if ( turnedOn ) VotvAudio.PlayNetworked( "/Game/audio/sort/buttonlong8", WorldPosition, .5f, 1.25f, 400 );
	}

	/// <summary>The textbox commit: names are cut to 16 characters.</summary>
	[Rpc.Host]
	public void RequestRename( string name )
	{
#if VOTV_TRUSTED
		if ( Relay( nameof( RequestRename ), () => HostRename( name ), name ) ) return;
#endif
		HostRename( name );
	}

	void HostRename( string name )
	{
		if ( !Networking.IsHost || string.IsNullOrWhiteSpace( name ) ) return;
		name = name.Trim();
		CamName = name.Length > 16 ? name[..16] : name;
	}
}
