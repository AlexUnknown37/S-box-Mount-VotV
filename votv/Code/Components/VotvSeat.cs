namespace Votv;

/// <summary>
/// A VotV sitBox_C seat (chairs, benches, couches, toilets, beds): s&box's <see cref="BaseChair"/> placed where the
/// sitBox seats the player, so use sits down and jump/use stands up, in Sandbox and VotV mode alike. In VotV mode a
/// seat that is on a bed sleeps instead.
/// </summary>
/// <remarks>
/// The map builder puts each seat on its own child of the chair (benches have up to three), with a small box so the
/// use trace can pick the one you look at. SeatPosition is that child, EyePosition the sitBox @location above it.
/// </remarks>
[Title( "VotV Seat" ), Category( "Voices of the Void" ), Icon( "event_seat" )]
public sealed class VotvSeat : BaseChair, Component.IPressable
{
	/// <summary>sitBox @location: the seated eye point above the seat, inches.</summary>
	[Property] public Vector3 EyeOffset { get; set; } = new( 0, 0, 23.6f );

	bool Sleeps => VotvShared.IsVotvMode?.Invoke() == true && VotvShared.SleepInBed != null && VotvSurvival.IsBed( GameObject );

	// BaseChair's Press isn't virtual, so the interface is implemented again here to get in front of it.
	bool Component.IPressable.Press( Component.IPressable.Event e )
	{
		if ( !Sleeps || e.Source is not PlayerController { IsProxy: false } ) { EnsureAnchors(); return Press( e ); }
		VotvShared.SleepInBed.Invoke( GameObject );
		return true;
	}

	public override bool CanLeave( PlayerController player )
	{
		EnsureAnchors();
		return base.CanLeave( player );
	}

	Component.IPressable.Tooltip? Component.IPressable.GetTooltip( Component.IPressable.Event e ) =>
		IsOccupied ? null : Sleeps ? new( "Sleep", "bed", "" ) : new( TooltipTitle, TooltipIcon, TooltipDescription );

	protected override void OnAwake()
	{
		base.OnAwake();
		EnsureAnchors();
	}

	/// <summary>
	/// The eye and exit children are NotSaved, so a seat that was copied (a chair stashed and dropped again, a network
	/// snapshot) keeps an ExitPoints array of nulls: BaseChair.ScoreExitPoint then throws and nobody can stand up.
	/// </summary>
	void EnsureAnchors()
	{
		if ( !SeatPosition.IsValid() ) SeatPosition = GameObject;
		if ( !EyePosition.IsValid() )
		{
			EyePosition = new GameObject( GameObject, true, "Eyes" ) { LocalPosition = EyeOffset, Flags = GameObjectFlags.NotSaved };
		}
		if ( ExitPoints is null || ExitPoints.Length == 0 || ExitPoints.Any( e => !e.IsValid() ) )
		{
			// Step off forward, to either side, or behind (helpful when a chair is tucked up against a desk).
			ExitPoints = new[] { new Vector3( 32, 0, 0 ), new Vector3( 0, 32, 0 ), new Vector3( 0, -32, 0 ), new Vector3( -32, 0, 0 ) }
				.Select( p => new GameObject( GameObject, true, "Exit" ) { LocalPosition = p, Flags = GameObjectFlags.NotSaved } ).ToArray();
		}
	}
}
