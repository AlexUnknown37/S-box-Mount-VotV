using System;

namespace Votv;

#if VOTV_TRUSTED
public sealed partial class VotvFixture : Sandbox.Internal.IUpdateSubscriber { }
#endif

/// <summary>
/// VotV's sink_C and toilet_C (no use boxes: the "Use" prompt is the actor's own mesh, lookAt "Use").
/// sink: action 5 flips @isOn, and updIsOn sets eff_waterSink and the Audio component (waterRiverLoop, volume 0.1,
/// pitch 2) active. toilet: use plays the yoilet AudioComponent, hints "+5 stamina" and sets the player's @pooped to
/// 180 s; using it again before that hints "I do not want to use it right now".
/// </summary>
[Title( "VotV Fixture" ), Category( "Voices of the Void" ), Icon( "water_drop" )]
public sealed partial class VotvFixture : Component, Component.IPressable
{
	[Property] public bool Toilet { get; set; }
	[Property] public bool Shower { get; set; }
	/// <summary>The pak AudioComponent's sound, world position, volume and pitch.</summary>
	[Property] public string Sound { get; set; }
	[Property] public Vector3 SoundPosition { get; set; }
	[Property] public float Volume { get; set; } = 1;
	[Property] public float Pitch { get; set; } = 1;

#pragma warning disable CS0618 // This DLL has no generated Sync setter; Query polling lets the engine observe changes.
	/// <summary>sink @isOn.</summary>
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public bool Running { get; set; }
#pragma warning restore CS0618

	/// <summary>toilet: mainPlayer @pooped = 180 after a use; it is the local player's own timer.</summary>
	const float ToiletCooldown = 180;
	static TimeUntil _toiletReady;

	bool _shown;
	SoundHandle _loop;

	public Component.IPressable.Tooltip? GetTooltip( Component.IPressable.Event e ) =>
		new( "Use", Toilet ? "wc" : Shower ? "shower" : "water_drop",
			Toilet ? "Toilet" : Shower ? (Running ? "Shower (running)" : "Shower") : Running ? "Sink (running)" : "Sink" );

	public bool Press( Component.IPressable.Event e )
	{
		if ( e.Source is not PlayerController { IsProxy: false } ) return false;
		if ( Toilet )
		{
			if ( _toiletReady > 0 ) { VotvShared.ShowToast( "I do not want to use it right now" ); return true; }
			_toiletReady = ToiletCooldown;
			VotvShared.ShowToast( "+5 stamina" );
		}
		else if ( Shower && !Running )
		{
			VotvShared.ExtinguishLocal?.Invoke();
			VotvShared.ShowToast( "Shower on — refreshing!" );
		}
		RequestUse();
		return true;
	}

	protected override void OnUpdate()
	{
		if ( Shower && Running )
		{
			var local = Scene.GetAllComponents<PlayerController>().FirstOrDefault( p => p.IsValid() && !p.IsProxy );
			if ( local.IsValid() && local.WorldPosition.Distance( WorldPosition ) < 64f )
				VotvShared.ExtinguishLocal?.Invoke();
		}
		if ( Toilet || _shown == Running ) return;
		_shown = Running;
		_loop?.Stop();
		_loop = Running ? VotvAudio.Loop( Sound, SoundPosition, Volume, 400 ) : null;
		if ( _loop is not null ) _loop.Pitch = Pitch;
	}

	protected override void OnDisabled()
	{
		_loop?.Stop();
		_loop = null;
		_shown = false;
	}

	[Rpc.Host]
	public void RequestUse()
	{
#if VOTV_TRUSTED
		var method = Game.TypeLibrary.GetType<VotvFixture>()?.GetMethod( nameof( RequestUse ) );
		if ( method == null ) { if ( Networking.IsHost ) HostUse(); return; }
		var wrapped = new WrappedMethod
		{
			Object = this, MethodIdentity = method.Identity, MethodName = nameof( RequestUse ), TypeName = typeof( VotvFixture ).FullName,
			Attributes = new Attribute[] { new Rpc.HostAttribute() }, Resume = HostUse
		};
		__rpc_Wrapper( in wrapped );
#else
		HostUse();
#endif
	}

	void HostUse()
	{
		if ( !Networking.IsHost || !VotvRpcGuard.CallerNear( Scene, WorldPosition, 250 ) ) return;
		if ( Toilet ) VotvAudio.PlayNetworked( Sound, SoundPosition, Volume, Pitch, 400 );
		else Running = !Running;
	}
}
