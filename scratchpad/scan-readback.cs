var scene = Game.ActiveScene;
var recv = scene.GetAllComponents<Votv.VotvReceiver>().Single();
var prop = recv.GetType().GetProperty( "Desk", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic );
var lists = recv.GetType().GetProperty( "Lists", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic );
var state = (Votv.Signals.DeskState)prop.GetValue( recv );
var archive = ((Votv.Signals.DeskLists)lists.GetValue( recv )).Archive;
int R( float f ) => (int)MathF.Round( f );
return new {
	state.Vertices, state.View, state.Azimuth, state.Elevation, state.Signal, state.Detector, state.Downloaded, state.CanSave,
	state.CoordLog, Archive = archive,
	Dishes = scene.GetAllComponents<Votv.VotvDish>().Where( d => d.Antenna.IsValid() ).OrderBy( d => d.Callsign )
		.Select( d => new { d.Callsign, Yaw = R( d.WorldRotation.Yaw() ), Roll = R( (d.WorldRotation.Inverse * d.Antenna.WorldRotation).Angles().roll ) } ).ToArray()
};

