var c = Game.ActiveScene.GetAllComponents<Votv.VotvComputer>().Single( c => c.Station == "Coordinates" );
c.GetType().GetMethod( "Close", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic ).Invoke( c, null );
return "closed";
