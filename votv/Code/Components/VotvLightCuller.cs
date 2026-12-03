using System;

namespace Votv;

#if VOTV_TRUSTED
// The client DLL build doesn't run s&box's source generator, so tick subscription is declared by hand (see VotvCaveGenerator).
public sealed partial class VotvLightCuller : Sandbox.Internal.IUpdateSubscriber { }
#endif

/// <summary>
/// One manager for distance culling, run a few times a second against the camera: the map's ~200 point/spot lights are
/// on only within Radius * 2.5 + 800 in and cast shadows only within <see cref="ShadowDistance"/> (base lights authored
/// with shadows are off when they get no shadow slot, and the basement and the floors above gate each other); every
/// <see cref="VotvInstances"/> set hides its far copies, <see cref="VotvGrass"/> grows and drops its cells, and far <see cref="VotvDecal"/>s and <see cref="VotvTextSign"/>s
/// are switched off. It also drives the indoor room tone (<see cref="VotvAmbienceZone.Tick"/>).
/// </summary>
/// <remarks>
/// It toggles the Light component, never its GameObject, so VotvReceiver's base power switch (which toggles the
/// "votv-base-light" GameObjects) still wins.
/// </remarks>
[Title( "VotV Light Culler" ), Category( "Voices of the Void" ), Icon( "lightbulb" )]
public sealed partial class VotvLightCuller : Component
{
	[Property] public float Interval { get; set; } = 0.25f;
	[Property] public float ShadowDistance { get; set; } = 1200f;

	/// <summary>Shadow maps are the expensive part: only this many in-range lights cast them, the camera's zone first.</summary>
	const int MaxShadowLights = 16;
	// A point light can redraw the scene in six directions. Alpha's dense interior lights share this face budget.
	const int AlphaShadowFaces = 36;

	readonly List<(Light Light, float Range, bool Shadows, VotvZones.Zone Zone)> _lights = new();
	readonly List<(Light Light, float Order, bool Indoor)> _shadowed = new();
	readonly List<PointLight> _activePoints = new();
	readonly List<SpotLight> _activeSpots = new();
	DirectionalLight _sun;
	bool _zoned;
	readonly List<Rigidbody> _unsettled = new();
	TimeUntil _next;

	protected override void OnStart()
	{
		_sun = Scene.GetAllComponents<DirectionalLight>().FirstOrDefault();
		foreach ( var light in Scene.GetAllComponents<Light>() )
		{
			var radius = light switch { PointLight p => p.Radius, SpotLight s => s.Radius, _ => -1f };
			if ( radius < 0 ) continue; // the sun and ambient stay on
			_lights.Add( (light, radius * 2.5f + 800f, light.Shadows, VotvZones.OfLight( light.WorldPosition )) );
		}
		// VotvMap gives the main map (the one with the Alpha base) its underground ambient probes.
		_zoned = Scene.GetAllComponents<EnvmapProbe>().Any( p => p.Priority >= 20 );
		if ( Networking.IsHost )
		{
			foreach ( var body in Scene.GetAllComponents<Rigidbody>() )
			{
				if ( !body.IsValid() || !body.Sleeping || !body.MotionEnabled ) continue;
				if ( body.GetComponent<VotvAtv>() != null || body.GetComponent<VotvComputer>() != null ) continue;
				if ( body.GetComponent<PlayerController>() != null ) continue;
				_unsettled.Add( body );
			}
		}
	}

	protected override void OnDestroy() => VotvAmbienceZone.StopAll();

	protected override void OnUpdate()
	{
		UpdateTextSignLighting();
		if ( _next > 0 ) return;
		_next = Interval;
		var camera = Scene.Camera;
		if ( camera is null ) return;
		var eye = camera.WorldPosition;
		if ( !_sun.IsValid() ) _sun = Scene.GetAllComponents<DirectionalLight>().FirstOrDefault();

		// Zone gate (main map): underground, the floors above and the lamp posts are dark; above ground, the basement is.
		// The stairwell sees both levels, so it gates nothing.
		var zone = _zoned ? VotvZones.OfCamera( eye ) : VotvZones.Zone.Outdoor;
		_shadowed.Clear();
		foreach ( var (light, range, shadows, at) in _lights )
		{
			if ( !light.IsValid() ) continue;
			var distance = light.WorldPosition.Distance( eye );
			var gated = _zoned && zone != VotvZones.Zone.Stairwell && (zone == VotvZones.Zone.Underground) != (at == VotvZones.Zone.Underground);
			var on = distance < range && !gated;
			var indoor = _zoned && at != VotvZones.Zone.Outdoor;
			// Lights in the camera's own zone get shadow slots first.
			var same = !_zoned || at == zone || (zone == VotvZones.Zone.Stairwell && at != VotvZones.Zone.Outdoor);
			// A lamp its switch or base power turned off (inactive holder) takes no shadow slot from one that's lit.
			// Hysteresis: a light holding a slot keeps it until a rival is ~4 m closer, so indoor lights don't flicker at the budget edge
			if ( on && shadows && (distance < ShadowDistance || indoor) && light.GameObject.Active ) _shadowed.Add( (light, distance + (same ? 0 : 100000) - (light.Shadows ? 150 : 0), indoor) );
			else if ( light.Shadows ) light.Shadows = false;
			if ( light.Enabled != on && !(on && shadows && indoor && light.GameObject.Active) ) light.Enabled = on;
		}
		_shadowed.Sort( ( a, b ) => a.Order.CompareTo( b.Order ) );
		int faces = _zoned ? AlphaShadowFaces : int.MaxValue;
		for ( var i = 0; i < _shadowed.Count; i++ )
		{
			var (light, _, indoor) = _shadowed[i];
			var cost = light is PointLight ? 6 : 1;
			var shadow = i < MaxShadowLights && faces >= cost;
			if ( shadow ) faces -= cost;
			if ( light.Shadows != shadow ) light.Shadows = shadow;
			// An indoor shadow-casting light without a slot goes dark: shadowless it would shine through floors and walls.
			var on = shadow || !indoor;
			if ( light.Enabled != on ) light.Enabled = on;
		}

		_activePoints.Clear();
		foreach ( var (light, _, _, _) in _lights )
			if ( light is PointLight p && p.IsValid() && p.Enabled && p.GameObject.Active ) _activePoints.Add( p );

		foreach ( var set in VotvInstances.Live )
			if ( set.Scene == Scene ) set.Cull( eye );
		foreach ( var grass in VotvGrass.Live )
			if ( grass.Scene == Scene ) grass.Cull( eye );
		foreach ( var decal in VotvDecal.Live )
			if ( decal.Scene == Scene ) decal.Cull( eye );
		foreach ( var sign in VotvTextSign.Live )
			if ( sign.Scene == Scene ) sign.Cull( eye, _sun );
		VotvAmbienceZone.Tick( Scene, eye, Interval );

		// Host: gently wake sleeping loose props that started floating in midair once a player nears them (max 24/tick)
		if ( Networking.IsHost && _unsettled.Count > 0 )
		{
			int woken = 0;
			for ( int i = _unsettled.Count - 1; i >= 0 && woken < 24; i-- )
			{
				var body = _unsettled[i];
				if ( !body.IsValid() || !body.Sleeping || !body.MotionEnabled ) { _unsettled.RemoveAt( i ); continue; }
				if ( body.WorldPosition.Distance( eye ) > 1000f ) continue;
				_unsettled.RemoveAt( i );
				var mr = body.GetComponent<ModelRenderer>();
				var bounds = mr.IsValid() ? mr.Bounds : BBox.FromPositionAndSize( body.WorldPosition, 4f );
				var bottom = new Vector3( bounds.Center.x, bounds.Center.y, bounds.Mins.z );
				var trace = Scene.Trace.Ray( bottom + Vector3.Up * 1.5f, bottom - Vector3.Up * 240f )
					.IgnoreGameObjectHierarchy( body.GameObject ).WithoutTags( "trigger", "water" ).Run();
				// Ray starts 1.5 in above Mins.z, so trace.Distance > 2.5 in means > 1 in of actual empty air underneath
				if ( !trace.Hit || trace.Distance > 2.5f )
				{
					body.Sleeping = false;
					woken++;
				}
			}
		}
	}

	void UpdateTextSignLighting()
	{
		var anyVisible = false;
		for ( var i = 0; i < VotvTextSign.Live.Count; i++ )
		{
			var s = VotvTextSign.Live[i];
			if ( s.Scene == Scene && s.IsVisible ) { anyVisible = true; break; }
		}
		if ( !anyVisible ) return;

		_activeSpots.Clear();
		foreach ( var spot in Scene.GetAllComponents<SpotLight>() )
			if ( spot.IsValid() && spot.Enabled && spot.GameObject.Active ) _activeSpots.Add( spot );

		var dn = VotvDayNight.Find( Scene );
		float dayFactor = 1f;
		if ( dn.IsValid() )
		{
			var h = MathF.Sin( (dn.TimeOfDay - .25f) * MathF.PI * 2f );
			var t = Math.Clamp( (h - -.15f) / (.3f - -.15f), 0f, 1f );
			dayFactor = t * t * (3f - 2f * t);
		}

		for ( var i = 0; i < VotvTextSign.Live.Count; i++ )
		{
			var sign = VotvTextSign.Live[i];
			if ( sign.Scene == Scene && sign.IsVisible )
				sign.UpdateLighting( _sun, dayFactor, _activePoints, _activeSpots );
		}
	}
}
