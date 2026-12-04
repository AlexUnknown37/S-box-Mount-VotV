namespace Votv;

/// <summary>What each player has in hand, shown on their body for everyone (<see cref="VotvTools.ShowInHand"/>).</summary>
public sealed partial class VotvWorldSync
{
	/// <summary>Any player: every machine puts <paramref name="model"/> in the caller's hand (empty: nothing).</summary>
	[Rpc.Broadcast]
	public void ShowHeldItem( string model, string propId, bool swings )
	{
#if VOTV_TRUSTED
		if ( Relay( nameof( ShowHeldItem ), ToAll, () => VotvTools.ShowInHand( VotvRpcGuard.Caller( Scene ), model, propId, swings ), model ?? "", propId ?? "", swings ) ) return;
#endif
		VotvTools.ShowInHand( VotvRpcGuard.Caller( Scene ), model, propId, swings );
	}

	/// <summary>Any player: every machine plays the caller's swing.</summary>
	[Rpc.Broadcast]
	public void SwingHeldItem()
	{
#if VOTV_TRUSTED
		if ( Relay( nameof( SwingHeldItem ), ToAll, () => VotvTools.SwingInHand( VotvRpcGuard.Caller( Scene ) ) ) ) return;
#endif
		VotvTools.SwingInHand( VotvRpcGuard.Caller( Scene ) );
	}
}
