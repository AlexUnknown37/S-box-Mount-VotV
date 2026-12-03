using System;
using Sandbox.UI;
using Sandbox.UI.Construct;

namespace Votv;

/// <summary>
/// The coop admin window (F7 or <c>votv_admin</c>): the shared clock and the host's survival rules on
/// <see cref="VotvDayNight"/> (with the Day Tracker) and the <see cref="VotvWeather"/> controls, plus heal / cure for every player. Everyone can look; only the host can change anything.
/// </summary>
static class VotvAdminMenu
{
	public const string Kind = "admin";

	/// <summary>A label that re-reads its text every frame, so the clock and switches follow the synced values.</summary>
	sealed class LiveLabel : Label
	{
		public Func<string> Read;

		public override void Tick()
		{
			base.Tick();
			if ( Read?.Invoke() is { } text && text != Text ) Text = text;
		}
	}

	public static void Toggle( VotvPlayerSystem system )
	{
		if ( system.ModalKind == Kind ) system.CloseModal();
		else system.OpenModal( Kind, root => Build( system, root ) );
	}

	[ConCmd( "votv_admin" )]
	public static void Command()
	{
		var system = Game.ActiveScene?.GetAllComponents<VotvPlayerSystem>().FirstOrDefault();
		if ( system is null ) { Sandbox.Internal.GlobalGameNamespace.Log.Warning( "votv_admin: load a VotV map first." ); return; }
		Toggle( system );
	}

	/// <summary><c>votv_effect &lt;lsd|foodPoison|nausea|sleepy|bloodLoss|vaccine|vaccine_a|poo|burning|clear&gt; [strength] [seconds]</c> on yourself.</summary>
	[ConCmd( "votv_effect" )]
	public static void EffectCommand( string name = "", float strength = -1, float seconds = -1 )
	{
		var system = Game.ActiveScene?.GetAllComponents<VotvPlayerSystem>().FirstOrDefault();
		if ( system is null || !system.IsVotvMode ) { Sandbox.Internal.GlobalGameNamespace.Log.Warning( "votv_effect: enter VotV mode (P) on a VotV map first." ); return; }
		if ( (name ?? "").Equals( "clear", StringComparison.OrdinalIgnoreCase ) ) system.Effects.Clear();
		else system.Effects.Add( name, strength, seconds );
	}

	static void Build( VotvPlayerSystem system, Panel root )
	{
		var window = VotvUi.Window( root, "COOP ADMIN", system.CloseModal );
		var clock = VotvDayNight.Find( system.Scene );
		var host = VotvDayNight.CanAdmin;
		var status = window.Add.Panel( "row" );
		Live( status, "name", () => clock.IsValid() ? $"{clock.Tracker}  ·  {clock.TimeScale:0.#}x" : "No day/night clock on this map" );
		status.Add.Label( !Networking.IsActive ? "OFFLINE (you make the rules)" : host ? "HOST (you make the rules)" : "CLIENT · host-only controls", "dim" );
		if ( !clock.IsValid() ) return;

		void Act( Action change )
		{
			if ( !VotvDayNight.CanAdmin ) { system.Toast( "Only the host can change these." ); return; }
			if ( clock.IsValid() ) change();
		}

		var cols = window.Add.Panel( "cols" );
		var time = cols.Add.Panel( "col" );
		time.Add.Label( "DAY / NIGHT", "dim" );
		var cycle = time.Add.Panel( "row" );
		cycle.Add.Label( "Cycle", "name" );
		Switch( cycle, () => clock.DayNightEnabled, v => Act( () => clock.RequestSetDayNight( v ) ), host, "RUNNING", "FROZEN" );
		var presets = time.Add.Panel( "row" );
		foreach ( var (label, at) in new[] { ("Day 12:00", .5f), ("Night 00:00", 0f), ("Dawn 06:30", 6.5f / 24), ("Dusk 19:30", 19.5f / 24) } )
			VotvUi.Button( presets, label, () => Act( () => clock.RequestSetTime( at ) ), host );
		var step = time.Add.Panel( "row" );
		VotvUi.Button( step, "-1h", () => Act( () => clock.RequestSetTime( clock.TimeOfDay - 1 / 24f ) ), host );
		VotvUi.Button( step, "+1h", () => Act( () => clock.RequestSetTime( clock.TimeOfDay + 1 / 24f ) ), host );

		var rules = cols.Add.Panel( "col" );
		rules.Add.Label( "SURVIVAL (all players)", "dim" );
		Rule( rules, "Damage", () => clock.DamageEnabled, v => Act( () => clock.RequestSetDamage( v ) ), host );
		Rule( rules, "Hunger", () => clock.HungerEnabled, v => Act( () => clock.RequestSetHunger( v ) ), host );
		Rule( rules, "Tiredness / sleep", () => clock.TirednessEnabled, v => Act( () => clock.RequestSetTiredness( v ) ), host );
		Rule( rules, "Nightmares", () => clock.NightmaresEnabled, v => Act( () => clock.RequestSetNightmares( v ) ), host );
		rules.Add.Label( "QUICK UTILITIES (all players)", "dim" );
		var tools = rules.Add.Panel( "row" );
		VotvUi.Button( tools, "Heal / refill stats", () => Act( () => clock.RestoreEveryone( false ) ), host );
		VotvUi.Button( tools, "Clear status effects", () => Act( () => clock.RestoreEveryone( true ) ), host );
		var pace = rules.Add.Panel( "row" );
		VotvUi.Button( pace, "Desk 1x (0.9.0n)", () => Act( () => VotvReceiver.PaceCommand( 1f ) ), host );
		VotvUi.Button( pace, "Desk 5x (fast)", () => Act( () => VotvReceiver.PaceCommand( 5f ) ), host );
		VotvUi.Button( pace, "Trigger nightmare", () =>
		{
			if ( !system.IsVotvMode ) { system.Toast( "Enter VotV mode (P) first." ); return; }
			system.CloseModal();
			system.Dream.StartRandom();
		} );

		// VotvWeather: the cheat menu's rain / superfog / superstorm, snow and a lightning strike, all through host RPCs.
		var weather = VotvWeather.Find( system.Scene );
		if ( !weather.IsValid() ) return;
		var sky = cols.Add.Panel( "col" );
		sky.Add.Label( "WEATHER", "dim" );
		var state = sky.Add.Panel( "row" );
		Live( state, "name", () => weather.IsValid()
			? $"{(weather.Superstorm ? "Storm" : weather.RainTarget ? "Rain" : "Dry")} {weather.Rain * 100:0}%  ·  Fog {weather.FogLevel:0.0}{(weather.SnowEnabled ? "  ·  Snow" : "")}" : "" );
		void Weather( string verb, bool on = true )
		{
			if ( !VotvDayNight.CanAdmin ) { system.Toast( "Only the host can change these." ); return; }
			if ( weather.IsValid() ) weather.RequestWeather( verb, on );
		}
		var weather1 = sky.Add.Panel( "row" );
		VotvUi.Button( weather1, "Clear", () => Weather( "clear" ), host );
		VotvUi.Button( weather1, "Rain", () => Weather( "rain" ), host );
		VotvUi.Button( weather1, "Storm", () => Weather( "storm", !weather.Superstorm ), host );
		var weather2 = sky.Add.Panel( "row" );
		VotvUi.Button( weather2, "Fog", () => Weather( "fog" ), host );
		VotvUi.Button( weather2, "Snow", () => Weather( "snow", !weather.SnowEnabled ), host );
		VotvUi.Button( weather2, "Strike", () => Weather( "strike" ), host );
	}

	static void Rule( Panel parent, string name, Func<bool> read, Action<bool> set, bool enabled )
	{
		var row = parent.Add.Panel( "row" );
		row.Add.Label( name, "name" );
		Switch( row, read, set, enabled, "ON", "OFF" );
	}

	/// <summary>A button showing the live state; a click asks for the opposite.</summary>
	static void Switch( Panel parent, Func<bool> read, Action<bool> set, bool enabled, string on, string off )
	{
		var button = new LiveLabel { Read = () => read() ? on : off };
		button.AddClass( enabled ? "btn" : "btn off" );
		parent.AddChild( button );
		if ( enabled ) button.AddEventListener( "onclick", () => set( !read() ) );
	}

	static void Live( Panel parent, string classes, Func<string> read )
	{
		var label = new LiveLabel { Read = read };
		label.AddClass( classes );
		parent.AddChild( label );
	}
}
