var scene = Game.ActiveScene;
var recv = scene.GetAllComponents<Votv.VotvReceiver>().Single();
var prop = recv.GetType().GetProperty( "Desk", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic );
var listsProp = recv.GetType().GetProperty( "Lists", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic );
Votv.Signals.DeskState State() => (Votv.Signals.DeskState)prop.GetValue( recv );
Votv.Signals.DeskLists Lists() => (Votv.Signals.DeskLists)listsProp.GetValue( recv );
var desk = scene.GetAllComponents<Votv.VotvComputer>().Single( c => c.Station == "Download" );
var before = Lists().Archive.Count;
if ( !State().CanSave ) throw new Exception( "Readback says Save is disabled" );
desk.SendCommand( "save" );
for ( var i = 0; i < 16 && (State().Signal != null || Lists().Archive.Count != before + 1); i++ )
	await Task.Delay( 150, cancellationToken );
if ( State().Signal != null || Lists().Archive.Count != before + 1 ) throw new Exception( "Save did not archive and clear the active signal" );
return new { Networking.IsHost, Archive = Lists().Archive.Count, State().Signal, State().Detector, State().Downloaded };
