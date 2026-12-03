using System;
using System.Collections.Generic;

namespace Votv;

#if VOTV_TRUSTED
public sealed partial class VotvKitchen : Sandbox.Internal.IUpdateSubscriber, Sandbox.Internal.IFixedUpdateSubscriber { }
#endif

/// <summary>
/// VotV's <c>kitchen_C</c> stove & oven cooking unit. Toggle power on/off to heat raw/cold food items
/// resting on the stovetop or inside the oven cavity: raw potatoes, shrimp, meat patties, steaks, dough,
/// and fish cook into their cooked <c>list_props</c> rows; leaving them past 375 K chars them to <c>burntFood</c>.
/// </summary>
[Title( "VotV Kitchen Stove/Oven" ), Category( "Voices of the Void" ), Icon( "local_fire_department" )]
public sealed partial class VotvKitchen : Component, Component.IPressable
{
	const float HeatRate = 10f, CookedAt = 305f, BurnAt = 378f, SyncEvery = .5f;
	const string SizzleLoop = "/Game/audio/effects/microwave_loop";

#pragma warning disable CS0618
	[Sync( SyncFlags.FromHost | VotvSyncFlags.Poll )] public bool Running { get; set; }
#pragma warning restore CS0618

	TimeSince _sinceSync;
	bool _shown;
	SoundHandle _loop;
	PointLight _glow;

	public Component.IPressable.Tooltip? GetTooltip( Component.IPressable.Event e ) =>
		new( Running ? "Turn off stove / oven" : "Turn on stove / oven", "local_fire_department",
			Running ? "Heating food on burners & in oven" : "Place raw food on burners or in oven to cook" );

	public bool Press( Component.IPressable.Event e )
	{
		if ( e.Source is not PlayerController { IsProxy: false } ) return false;
		RequestToggle();
		return true;
	}

	[Rpc.Host]
	public void RequestToggle()
	{
#if VOTV_TRUSTED
		var method = Game.TypeLibrary.GetType<VotvKitchen>()?.GetMethod( nameof( RequestToggle ) );
		if ( method == null ) { if ( Networking.IsHost ) HostToggle(); return; }
		var wrapped = new WrappedMethod
		{
			Object = this, MethodIdentity = method.Identity, MethodName = nameof( RequestToggle ), TypeName = typeof( VotvKitchen ).FullName,
			Attributes = new Attribute[] { new Rpc.HostAttribute() }, Resume = HostToggle
		};
		__rpc_Wrapper( in wrapped );
#else
		HostToggle();
#endif
	}

	void HostToggle()
	{
		if ( !Networking.IsHost || !VotvRpcGuard.CallerNear( Scene, WorldPosition, 260 ) ) return;
		Running = !Running;
		VotvAudio.PlayNetworked( Running ? "/Game/audio/effects/turnon" : "/Game/audio/effects/turnoff", WorldPosition, .6f );
	}

	protected override void OnFixedUpdate()
	{
		if ( !Networking.IsHost || !Running ) return;
		// Check base power: stove needs utility power.
		var recv = VotvReceiver.Of( Scene );
		if ( recv.IsValid() && recv.Desk.Power is { Length: >= 5 } p && !p[4] ) { Running = false; return; }

		var sync = VotvWorldSync.Find( Scene );
		var send = _sinceSync >= SyncEvery;
		if ( send ) _sinceSync = 0;

		var zone = BBox.FromPositionAndSize( WorldPosition + Vector3.Up * 24f, new Vector3( 110f, 110f, 76f ) );
		var foods = Scene.FindInPhysics( zone )
			.Select( go => go.Components.Get<VotvPropMeta>( FindMode.EverythingInSelfAndAncestors ) )
			.Where( m => m.IsValid() && m.GameObject.Active && m.GameObject != GameObject
				&& (VotvSurvival.Edible( m.Kind, m.PropId, m.ActorClass ) || CookedRow( m ) != null) )
			.Distinct()
			.ToList();

		foreach ( var food in foods )
		{
			if ( food.Temperature < 293f ) food.Temperature = 293f;
			food.Temperature += HeatRate * Time.Delta;
			var changed = false;
			if ( !food.Cooked && food.Temperature >= CookedAt )
			{
				food.Cooked = true;
				changed = true;
				if ( CookedRow( food ) is { } cooked && VotvPropCatalog.Catalog?.Props.ContainsKey( cooked ) == true )
				{
					VotvWorldSync.Become( food, cooked );
					if ( food.UsesLeft > 0 ) food.UsesLeft = Math.Min( food.UsesLeft, VotvSurvival.BitesFor( cooked, food.DisplayName ) );
					var advancement = cooked switch { "bread" => "baker_bread", "pizza" => "baker_pizza", "cookie" => "baker_cookies", _ => null };
					if ( advancement != null ) VotvAdvancements.Record( Scene, advancement );
				}
				VotvAudio.PlayNetworked( "/Game/audio/effects/microwave_ding", food.WorldPosition, .55f );
			}
			else if ( food.Temperature >= BurnAt && !string.Equals( food.PropId, "burntFood", StringComparison.OrdinalIgnoreCase ) )
			{
				changed = true;
				VotvWorldSync.Become( food, "burntFood" );
				VotvAudio.PlayNetworked( "/Game/audio/effects/sparkLong-01", food.WorldPosition, .5f );
			}
			if ( send || changed ) sync?.SyncFood( food );
		}
	}

	static string CookedRow( VotvPropMeta meta )
	{
		var id = !string.IsNullOrEmpty( meta.PropId ) ? meta.PropId
			: VotvPropCatalog.Catalog?.Props.Values.FirstOrDefault( p => p.Class == meta.ActorClass )?.Id ?? "";
		return id.ToLowerInvariant() switch
		{
			"potato" => "potato_c",
			"potato_h" => "potato_hc",
			"potato_q" => "potato_qc",
			"shrimp_r" or "shrimpa_r" => "shrimpa_c",
			"rawpatty" or "cookingfood_rawpatty" => "burger",
			"rawsausage" or "cookingfood_rawsausage" => "hotdog",
			"rawsteak" or "cookingfood_rawsteak" => "steak",
			"doughball" or "breadmold" => "bread",
			"cookiedough" or "cookietray" => "cookie",
			"pizzad" or "cfood_pizzad_pepp" => "pizza",
			_ when id.StartsWith( "fishsteak_", StringComparison.OrdinalIgnoreCase ) => "fishsteakC_" + id["fishsteak_".Length..],
			_ => null
		};
	}

	protected override void OnUpdate()
	{
		if ( _shown == Running ) return;
		_shown = Running;
		_loop?.Stop();
		_loop = Running ? VotvAudio.Loop( SizzleLoop, WorldPosition + Vector3.Up * 20f, .25f, 350f ) : null;
		if ( _loop != null ) _loop.Pitch = .65f;
		if ( Running && !_glow.IsValid() )
		{
			var go = new GameObject( GameObject, true, "Oven glow" ) { NetworkMode = NetworkMode.Never, LocalPosition = Vector3.Up * 18f };
			_glow = go.AddComponent<PointLight>();
			(_glow.LightColor, _glow.Radius, _glow.Attenuation, _glow.Shadows) = (new Color( 1f, .42f, .12f ) * 1.4f, 44f, 10000f / (10f * 10f), false);
		}
		else if ( !Running && _glow.IsValid() ) { _glow.GameObject.Destroy(); _glow = null; }
	}

	protected override void OnDisabled()
	{
		_loop?.Stop();
		_loop = null;
		_shown = false;
		if ( _glow.IsValid() ) _glow.GameObject.Destroy();
		_glow = null;
	}
}
