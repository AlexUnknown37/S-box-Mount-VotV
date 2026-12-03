using System;

namespace Votv;

#if VOTV_TRUSTED
public sealed partial class VotvGarageDoor : Sandbox.Internal.IUpdateSubscriber { }
#endif

/// <summary>
/// VotV's garage_C roller shutter. garage.set shrinks its "Box" collision into the top over the 8 s move timeline
/// (extent z lerp(175, 0), centre z 350 - extent); the shutter model does the same here: <see cref="Roll"/> is a pivot at
/// the top edge holding the bind-pose shutter and the collider, squashed toward the top as it opens.
/// </summary>
[Title( "VotV Garage Door" ), Category( "Voices of the Void" ), Icon( "garage" )]
public sealed partial class VotvGarageDoor : Component
{
	[Property] public string Key { get; set; }
	/// <summary>Pivot at the top edge; its children are the shutter model and its BoxCollider.</summary>
	[Property] public GameObject Roll { get; set; }
	[Property] public float MoveTime { get; set; } = 8f;

#pragma warning disable CS0618 // This DLL has no generated Sync setter; Query polling lets the engine observe changes.
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public bool IsOpen { get; set; }
#pragma warning restore CS0618

	/// <summary>How far down the rolled-up shutter still hangs (VotV's box shrinks to zero; keep a sliver for the slats).</summary>
	const float OpenScale = 0.04f;

	float _amount;
	bool _shownOpen;
	/// <summary>A late joiner's synced state can land after OnStart: snap to it silently instead of an 8 s replay.</summary>
	TimeSince _born;

	protected override void OnStart()
	{
		_amount = IsOpen ? 1 : 0;
		_shownOpen = IsOpen;
		_born = 0;
		Apply();
	}

	/// <summary>Whether the shutter is still travelling (garage.runTrigger ignores presses while @mov).</summary>
	public bool Moving => _amount != (IsOpen ? 1f : 0f);

	protected override void OnUpdate()
	{
		if ( _born < 1f && !Networking.IsHost && IsOpen != _shownOpen )
		{
			_shownOpen = IsOpen;
			_amount = IsOpen ? 1 : 0;
			Apply();
		}
		if ( IsOpen != _shownOpen )
		{
			_shownOpen = IsOpen;
			VotvShared.Play( "garage", WorldPosition );
		}
		if ( !Moving ) return;
		var target = IsOpen ? 1f : 0f;
		var step = Time.Delta / MathF.Max( MoveTime, 0.1f );
		_amount = target > _amount ? MathF.Min( target, _amount + step ) : MathF.Max( target, _amount - step );
		Apply();
		if ( !Moving ) VotvShared.Play( "garage_stop", WorldPosition );
	}

	void Apply()
	{
		if ( !Roll.IsValid() ) return;
		Roll.LocalScale = new Vector3( 1, 1, MathX.Lerp( 1, OpenScale, _amount ) );
		// Fully up, nothing blocks the opening
		foreach ( var collider in Roll.GetComponentsInChildren<Collider>( true ) ) collider.Enabled = _amount < 0.95f;
	}

	/// <summary>A player pressed the wall button.</summary>
	[Rpc.Host]
	public void RequestToggle()
	{
#if VOTV_TRUSTED
		var method = Game.TypeLibrary.GetType<VotvGarageDoor>()?.GetMethod( nameof( RequestToggle ) );
		if ( method == null ) { if ( Networking.IsHost ) HostToggle(); return; }
		var wrapped = new WrappedMethod
		{
			Object = this, MethodIdentity = method.Identity, MethodName = nameof( RequestToggle ), TypeName = typeof( VotvGarageDoor ).FullName,
			Attributes = new Attribute[] { new Rpc.HostAttribute() }, Resume = HostToggle
		};
		__rpc_Wrapper( in wrapped );
#else
		HostToggle();
#endif
	}

	void HostToggle()
	{
		// The button is on the wall beside the shutter, up to ~6 m from its centre.
		if ( !Networking.IsHost || Moving || !VotvRpcGuard.CallerNear( Scene, WorldPosition, 400 ) ) return;
		IsOpen = !IsOpen;
	}
}

/// <summary>VotV's buttons_C: pressing it runs the trigger of its first @objects entry (the garage shutter).</summary>
[Title( "VotV Garage Button" ), Category( "Voices of the Void" ), Icon( "smart_button" )]
public sealed class VotvGarageButton : Component, Component.IPressable
{
	[Property] public VotvGarageDoor Target { get; set; }

	public Component.IPressable.Tooltip? GetTooltip( Component.IPressable.Event e ) =>
		new( "Garage door", "garage", Target is { IsOpen: true } ? "Press to close the garage" : "Press to open the garage" );

	public bool Press( Component.IPressable.Event e )
	{
		if ( e.Source is not PlayerController { IsProxy: false } || !Target.IsValid() ) return false;
		VotvAudio.PlayNetworked( "/Game/audio/effects/button_keypad_key", WorldPosition );
		Target.RequestToggle();
		return true;
	}
}
