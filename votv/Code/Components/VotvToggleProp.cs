using System;
using System.Collections.Generic;

namespace Votv;

#if VOTV_TRUSTED
public sealed partial class VotvToggleProp : Sandbox.Internal.IUpdateSubscriber { }
#endif

/// <summary>
/// A lamp (lampPost_C, ceilingLamp_C, desk lamps) or radio you switch with use: <see cref="Targets"/> are the switched
/// holders of its lights, <see cref="LoopSound"/> a pak sound looped while on. State is host-owned and synced.
/// </summary>
/// <remarks>Like <see cref="VotvLightSwitch"/> it toggles holder GameObjects, so VotvLightCuller and the base power never fight it.</remarks>
[Title( "VotV Toggle Prop" ), Category( "Voices of the Void" ), Icon( "power_settings_new" )]
public sealed partial class VotvToggleProp : Component, Component.IPressable
{
	[Property] public string Title { get; set; } = "Lamp";
	[Property] public List<GameObject> Targets { get; set; } = new();
	/// <summary>A pak sound path or VotvAudio alias looped while on (radios), or empty.</summary>
	[Property] public string LoopSound { get; set; }
	[Property] public float LoopVolume { get; set; } = 0.5f;

#pragma warning disable CS0618 // This DLL has no generated Sync setter; Query polling lets the engine observe changes.
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public bool On { get; set; } = true;
#pragma warning restore CS0618

	bool? _applied;
	SoundHandle _loop;
	TimeSince _born;

	protected override void OnStart() => _born = 0;

	public Component.IPressable.Tooltip? GetTooltip( Component.IPressable.Event e ) => new( Title, "power_settings_new", On ? "Turn off" : "Turn on" );

	public bool Press( Component.IPressable.Event e )
	{
		if ( e.Source is not PlayerController { IsProxy: false } ) return false;
		RequestToggle();
		return true;
	}

	protected override void OnUpdate()
	{
		if ( _loop is { IsStopped: false } ) _loop.Position = WorldPosition;
		if ( _applied == On ) return;
		// Every machine clicks from the synced state, so the sound is never sent.
		if ( _applied is not null && (_born > 1f || Networking.IsHost) ) VotvShared.Play( "switch", WorldPosition );
		_applied = On;
		foreach ( var target in Targets ) if ( target.IsValid() ) target.Enabled = On;
		_loop?.Stop();
		_loop = On && !string.IsNullOrEmpty( LoopSound ) ? VotvAudio.Loop( LoopSound, WorldPosition, LoopVolume, 600 ) : null;
	}

	protected override void OnDisabled()
	{
		_loop?.Stop();
		_loop = null;
		_applied = null;
	}

	[Rpc.Host]
	public void RequestToggle()
	{
#if VOTV_TRUSTED
		var method = Game.TypeLibrary.GetType<VotvToggleProp>()?.GetMethod( nameof( RequestToggle ) );
		if ( method == null ) { if ( Networking.IsHost ) HostToggle(); return; }
		var wrapped = new WrappedMethod
		{
			Object = this, MethodIdentity = method.Identity, MethodName = nameof( RequestToggle ), TypeName = typeof( VotvToggleProp ).FullName,
			Attributes = new Attribute[] { new Rpc.HostAttribute() }, Resume = HostToggle
		};
		__rpc_Wrapper( in wrapped );
#else
		HostToggle();
#endif
	}

	void HostToggle()
	{
		if ( Networking.IsHost && VotvRpcGuard.CallerNear( Scene, WorldPosition, 250 ) ) On = !On;
	}
}
