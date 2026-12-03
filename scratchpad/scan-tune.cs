var scene = Game.ActiveScene;
var recv = scene.GetAllComponents<Votv.VotvReceiver>().Single();
var prop = recv.GetType().GetProperty( "Desk", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic );
Votv.Signals.DeskState State() => (Votv.Signals.DeskState)prop.GetValue( recv );
var desk = scene.GetAllComponents<Votv.VotvComputer>().Single( c => c.Station == "Download" );
var player = scene.GetAllComponents<PlayerController>().Single( p => !p.IsProxy );
var initial = State();
if ( player.EyePosition.Distance( desk.WorldPosition ) > 215 ) throw new Exception( $"Download desk is out of reach at {player.EyePosition}" );
if ( initial.Signal != "mars" ) throw new Exception( "Mars has not formed" );
if ( desk.CapOpen ) throw new Exception( "Expected the delete cap closed at rest" );
desk.SendCommand( "discard" );
await Task.Delay( 400, cancellationToken );
if ( State().Signal == null ) throw new Exception( "Discard was accepted through the cap" );
desk.SendCommand( "cap" );
for ( var i = 0; i < 10 && !desk.CapOpen; i++ ) await Task.Delay( 90, cancellationToken );
if ( !desk.CapOpen ) throw new Exception( "Open cap did not replicate" );
desk.SendCommand( "cap" );
for ( var i = 0; i < 10 && desk.CapOpen; i++ ) await Task.Delay( 90, cancellationToken );
if ( desk.CapOpen ) throw new Exception( "Close cap did not replicate" );
desk.SendCommand( "save" );
await Task.Delay( 450, cancellationToken );
if ( State().Signal == null ) throw new Exception( "Partial save accepted" );
for ( var i = 0; i < 3 && !State().DirectionOk; i++ )
{
	desk.SendCommand( "direction" );
	await Task.Delay( 300, cancellationToken );
}
if ( !State().DirectionOk ) throw new Exception( "Could not set polarization" );
desk.SendCommand( "ftune 10" );
desk.SendCommand( "ptune 5" );
desk.SendCommand( "fsweep" );
desk.SendCommand( "psweep" );
var sw = System.Diagnostics.Stopwatch.StartNew();
bool freqDone = false, polDone = false;
while ( sw.Elapsed.TotalSeconds < 5 && !(freqDone && polDone) )
{
	var s = State();
	if ( !freqDone && s.Frequency >= 508 )
	{
		desk.SendCommand( "fsweep" );
		freqDone = true;
	}
	if ( !polDone && s.Polarity is >= 4 and < 100 )
	{
		desk.SendCommand( "psweep" );
		polDone = true;
	}
	await Task.Delay( 55, cancellationToken );
}
var tuned = State();
if ( !(freqDone && polDone) || tuned.FMatch < .84 || tuned.PMatch < .9 )
	throw new Exception( $"Filter tuning failed, freq {tuned.Frequency} ({tuned.FMatch}), pol {tuned.Polarity} ({tuned.PMatch})" );
while ( !State().CanSave && sw.Elapsed.TotalSeconds < 75 ) await Task.Delay( 250, cancellationToken );
var complete = State();
if ( !complete.CanSave ) throw new Exception( $"Signal incomplete: detector {complete.Detector}, data {complete.Downloaded}" );
return new { Networking.IsHost, complete.Signal, complete.Detector, complete.Downloaded, complete.Direction, complete.FMatch, complete.PMatch, complete.Frequency, complete.Polarity };
