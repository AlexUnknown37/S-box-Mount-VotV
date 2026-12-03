using System;

namespace Votv;

#if VOTV_TRUSTED
public sealed partial class VotvTapeUnit : Sandbox.Internal.IUpdateSubscriber { }
#endif

/// <summary>
/// wallunit_tapes_C (docs/spec-daily-hash-tape-email.md §4): two log-tape reels (a big "A" and a small "B") that record while the
/// unit is on, +dt/30 % per second each (+dt/10 with the tape-compression module, id 21). Slot value -1 is empty; the unit
/// starts on with A at 1 % and B at 0 %, as placed on untitled_1. A recorded reel is taken out as a <see cref="VotvItemKind.LogTape"/>
/// prop whose <see cref="VotvPropMeta.UsesLeft"/> is its fill (0..100 %), ready for the delivery drone.
/// </summary>
/// <remarks>
/// Use starts / stops it; crouch + use takes a reel out (only while stopped); use with a tape in hand puts it in.
/// shortcut: one collider for the whole unit instead of VotV's per-slot hitboxes; no reel animation.
/// </remarks>
[Title( "VotV Tape Unit" ), Category( "Voices of the Void" ), Icon( "album" )]
public sealed partial class VotvTapeUnit : Component, Component.IPressable
{
	/// <summary>list_props rows of the two reels: slot 0 is the big tape A, slot 1 the small tape B.</summary>
	static readonly string[] ReelProps = { "reel_1", "reel_0" };
	static readonly string[] ReelNames = { "Data tape A", "Data tape B" };

#pragma warning disable CS0618 // This DLL has no generated Sync setter; Query polling lets the engine observe changes.
	/// <summary>reelBig, 0..100 (-1 empty).</summary>
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public float Reel0Progress { get; set; } = 1;
	/// <summary>reelSmall, 0..100 (-1 empty).</summary>
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public float Reel1Progress { get; set; } = 0;
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public bool Recording { get; set; } = true;
#pragma warning restore CS0618

	public float Progress( int slot ) => slot == 0 ? Reel0Progress : Reel1Progress;

	void SetProgress( int slot, float value )
	{
		if ( slot == 0 ) Reel0Progress = value;
		else Reel1Progress = value;
	}

	ModelRenderer lamp;
	PointLight light;
	VotvReceiver receiver;

	protected override void OnStart()
	{
		if ( !Components.Get<Collider>( FindMode.EverythingInSelfAndDescendants ).IsValid() )
		{
			var box = AddComponent<BoxCollider>();
			(box.Scale, box.Static) = (new Vector3( 24, 12, 24 ), true);
		}
		(lamp, light) = VotvTransformer.Lamp( GameObject, Vector3.Up * 14, 1f, radius: 12f );
	}

	/// <summary>The reel speed: 30 s per 1 %, or 10 s with the tape-compression module installed.</summary>
	float Speed => (receiver.IsValid() ? receiver : receiver = VotvReceiver.Of( Scene ))?.Simulation?.HasModule( 21 ) == true ? 10f : 30f;

	protected override void OnUpdate()
	{
		if ( Networking.IsHost && Recording )
		{
			var step = Time.Delta / Speed;
			if ( Reel0Progress >= 0 && Reel0Progress < 100 ) Reel0Progress = MathF.Min( 100, Reel0Progress + step );
			if ( Reel1Progress >= 0 && Reel1Progress < 100 ) Reel1Progress = MathF.Min( 100, Reel1Progress + step );
		}
		var color = Recording ? new Color( .1f, 1f, .2f ) : new Color( 1f, .6f, .05f );
		if ( lamp.IsValid() ) lamp.Tint = color;
		if ( light.IsValid() ) light.LightColor = color * 1.0f;
	}

	static string Percent( float v ) => v < 0 ? "empty" : $"{v:0}%";

	public Component.IPressable.Tooltip? GetTooltip( Component.IPressable.Event e ) =>
		new( "Log tape recorder", "album", $"A {Percent( Reel0Progress )}  ·  B {Percent( Reel1Progress )}  ·  {(Recording ? "recording" : "stopped")}  ·  Use: start/stop  ·  Crouch+Use: take a tape out" );

	public bool Press( Component.IPressable.Event e )
	{
		if ( e.Source is not PlayerController { IsProxy: false } ) return false;
		if ( VotvShared.HeldItemKind?.Invoke() == VotvItemKind.LogTape ) return Insert();
		if ( Input.Down( "duck" ) ) return Eject();
		if ( Reel0Progress < 0 || Reel1Progress < 0 ) { VotvShared.ShowToast( "Cannot activate the machine, the tapes are not in the slot" ); return true; }
		VotvAudio.Play( "click", WorldPosition, .6f, 1, 400 );
		RequestSetActive( !Recording );
		return true;
	}

	bool Insert()
	{
		var item = Scene.GetAllComponents<VotvPlayerSystem>().FirstOrDefault()?.Inventory?.Equipped;
		if ( item is null ) return false;
		// The big tape goes in slot A, the small one in B; anything else takes the first free slot.
		var slot = ReelProps[0].Equals( item.PropId, StringComparison.OrdinalIgnoreCase ) ? 0
			: ReelProps[1].Equals( item.PropId, StringComparison.OrdinalIgnoreCase ) ? 1 : Reel0Progress < 0 ? 0 : 1;
		if ( Progress( slot ) >= 0 ) { VotvShared.ShowToast( "The tape slot is occupied" ); return true; }
		var fill = Math.Clamp( item.UsesLeft, 0, 100 );
		VotvShared.ConsumeHeldItem?.Invoke();
		VotvAudio.Play( "drive_in", WorldPosition, .8f, 1, 500 );
		RequestInsert( slot, fill );
		return true;
	}

	bool Eject()
	{
		if ( Recording ) { VotvShared.ShowToast( "The tapes are in motion" ); return true; }
		var slot = Reel0Progress >= 0 ? 0 : Reel1Progress >= 0 ? 1 : -1;
		if ( slot < 0 ) { VotvShared.ShowToast( "The slot is empty" ); return true; }
		VotvAudio.Play( "drive_out", WorldPosition, .8f, 1, 500 );
		RequestEject( slot );
		return true;
	}

	// ---------------------------------------------------------------- host requests

#if VOTV_TRUSTED
	static readonly Attribute[] ToHost = { new Rpc.HostAttribute() };

	bool Relay( string method, Action resume, params object[] args )
	{
		var description = Game.TypeLibrary.GetType<VotvTapeUnit>()?.GetMethod( method );
		if ( description == null ) return false;
		var wrapped = new WrappedMethod
		{
			Object = this, MethodIdentity = description.Identity, MethodName = method, TypeName = typeof( VotvTapeUnit ).FullName,
			Attributes = ToHost, Resume = resume
		};
		__rpc_Wrapper( in wrapped, args );
		return true;
	}
#endif

	bool Near => VotvRpcGuard.CallerNear( Scene, WorldPosition, 220 );

	[Rpc.Host]
	public void RequestSetActive( bool active )
	{
#if VOTV_TRUSTED
		if ( Relay( nameof( RequestSetActive ), () => HostSetActive( active ), active ) ) return;
#endif
		HostSetActive( active );
	}

	void HostSetActive( bool active )
	{
		if ( Networking.IsHost && Near && (!active || (Reel0Progress >= 0 && Reel1Progress >= 0)) ) Recording = active;
	}

	[Rpc.Host]
	public void RequestInsert( int slot, float fill )
	{
#if VOTV_TRUSTED
		if ( Relay( nameof( RequestInsert ), () => HostInsert( slot, fill ), slot, fill ) ) return;
#endif
		HostInsert( slot, fill );
	}

	void HostInsert( int slot, float fill )
	{
		if ( !Networking.IsHost || !Near || slot is < 0 or > 1 || Progress( slot ) >= 0 || !float.IsFinite( fill ) ) return;
		SetProgress( slot, Math.Clamp( fill, 0, 100 ) );
	}

	[Rpc.Host]
	public void RequestEject( int slot )
	{
#if VOTV_TRUSTED
		if ( Relay( nameof( RequestEject ), () => HostEject( slot ), slot ) ) return;
#endif
		HostEject( slot );
	}

	void HostEject( int slot )
	{
		if ( !Networking.IsHost || !Near || Recording || slot is < 0 or > 1 || Progress( slot ) < 0 ) return;
		var reel = VotvShared.SpawnCatalogProp?.Invoke( ReelProps[slot], WorldPosition + WorldRotation.Forward * 24 + Vector3.Up * 6, WorldRotation, WorldRotation.Forward * 40 );
		if ( !reel.IsValid() ) return;
		// The fill rides on the prop (UsesLeft = 0..100 %) so the drone sale and a re-insert both read it.
		var meta = reel.GetComponent<VotvPropMeta>() ?? reel.AddComponent<VotvPropMeta>();
		(meta.Kind, meta.UsesLeft, meta.DisplayName) = (VotvItemKind.LogTape, (int)MathF.Round( Progress( slot ) ), ReelNames[slot]);
		SetProgress( slot, -1 );
	}
}
