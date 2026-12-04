using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace Votv.Unreal;

/// <summary>A row-vector affine transform in Unreal space (v' = v * M), stored as 4x3.</summary>
public struct UMatrix
{
	// Rows: X axis, Y axis, Z axis (scaled), then translation
	public float M00, M01, M02, M10, M11, M12, M20, M21, M22, TX, TY, TZ;

	public static readonly UMatrix Identity = new() { M00 = 1, M11 = 1, M22 = 1 };

	public static UMatrix FromTRS( float[] location, float[] rotator, float[] scale )
	{
		float p = rotator[0] * MathF.PI / 180, y = rotator[1] * MathF.PI / 180, r = rotator[2] * MathF.PI / 180;
		float sp = MathF.Sin( p ), cp = MathF.Cos( p ), sy = MathF.Sin( y ), cy = MathF.Cos( y ), sr = MathF.Sin( r ), cr = MathF.Cos( r );
		return new UMatrix
		{
			M00 = cp * cy * scale[0], M01 = cp * sy * scale[0], M02 = sp * scale[0],
			M10 = (sr * sp * cy - cr * sy) * scale[1], M11 = (sr * sp * sy + cr * cy) * scale[1], M12 = -sr * cp * scale[1],
			M20 = -(cr * sp * cy + sr * sy) * scale[2], M21 = (cy * sr - cr * sp * sy) * scale[2], M22 = cr * cp * scale[2],
			TX = location[0], TY = location[1], TZ = location[2],
		};
	}

	/// <summary>An FTransform (unit quat x, y, z, w; translation; scale), as FQuatRotationTranslationMatrix builds it.</summary>
	public static UMatrix FromQuat( float[] q, float[] t, float[] s )
	{
		float x = q[0], y = q[1], z = q[2], w = q[3];
		return new UMatrix
		{
			M00 = (1 - 2 * (y * y + z * z)) * s[0], M01 = 2 * (x * y + w * z) * s[0], M02 = 2 * (x * z - w * y) * s[0],
			M10 = 2 * (x * y - w * z) * s[1], M11 = (1 - 2 * (x * x + z * z)) * s[1], M12 = 2 * (y * z + w * x) * s[1],
			M20 = 2 * (x * z + w * y) * s[2], M21 = 2 * (y * z - w * x) * s[2], M22 = (1 - 2 * (x * x + y * y)) * s[2],
			TX = t[0], TY = t[1], TZ = t[2],
		};
	}

	/// <summary>An FMatrix as cooked into instance data (16 floats, row-major).</summary>
	public static UMatrix FromFMatrix( ByteReader r )
	{
		var m = new UMatrix();
		m.M00 = r.F32(); m.M01 = r.F32(); m.M02 = r.F32(); r.F32();
		m.M10 = r.F32(); m.M11 = r.F32(); m.M12 = r.F32(); r.F32();
		m.M20 = r.F32(); m.M21 = r.F32(); m.M22 = r.F32(); r.F32();
		m.TX = r.F32(); m.TY = r.F32(); m.TZ = r.F32(); r.F32();
		return m;
	}

	/// <summary>this, then parent (Unreal's Child * Parent).</summary>
	public UMatrix Then( in UMatrix p ) => new()
	{
		M00 = M00 * p.M00 + M01 * p.M10 + M02 * p.M20, M01 = M00 * p.M01 + M01 * p.M11 + M02 * p.M21, M02 = M00 * p.M02 + M01 * p.M12 + M02 * p.M22,
		M10 = M10 * p.M00 + M11 * p.M10 + M12 * p.M20, M11 = M10 * p.M01 + M11 * p.M11 + M12 * p.M21, M12 = M10 * p.M02 + M11 * p.M12 + M12 * p.M22,
		M20 = M20 * p.M00 + M21 * p.M10 + M22 * p.M20, M21 = M20 * p.M01 + M21 * p.M11 + M22 * p.M21, M22 = M20 * p.M02 + M21 * p.M12 + M22 * p.M22,
		TX = TX * p.M00 + TY * p.M10 + TZ * p.M20 + p.TX, TY = TX * p.M01 + TY * p.M11 + TZ * p.M21 + p.TY, TZ = TX * p.M02 + TY * p.M12 + TZ * p.M22 + p.TZ,
	};
}

/// <summary>Placed static meshes of a level, resolved to world space.</summary>
public sealed class WorldData
{
	public sealed class Placement
	{
		/// <summary>Package path of the mesh, e.g. "/Game/meshes/barrel/crate".</summary>
		public string Mesh;
		public List<string> Materials;
		public List<UMatrix> Transforms = new();
		public string Owner;
		/// <summary>Class of <see cref="Owner"/>, e.g. "prop_C".</summary>
		public string OwnerClass;
		/// <summary>The component's name in its actor, e.g. "module_radio".</summary>
		public string Component;
		/// <summary>
		/// The level actor this belongs to once child actors are followed up to their ChildActorComponent's owner, e.g.
		/// "car1_2" for the ATV's radio prop. Equals <see cref="Owner"/> for ordinary actors.
		/// </summary>
		public string Root;
		public bool Collision = true;
		/// <summary>False for hidden components (or of hidden actors) kept only for their collision.</summary>
		public bool Visible = true;
		/// <summary>Unreal's CastShadow / bCastDynamicShadow (false on ceilingLamp_C fixtures so they don't shadow their own PointLight).</summary>
		public bool CastShadow = true;
		/// <summary>BodyInstance.bSimulatePhysics, from the component or its Blueprint template: a loose prop.</summary>
		public bool SimulatePhysics;
		/// <summary>BodyInstance.MassInKgOverride when bOverrideMass is set, else 0 (use the mesh's own mass).</summary>
		public float MassKg;
	}

	public sealed class Landscape
	{
		public UMatrix Transform;
		public int SectionBaseX, SectionBaseY, ComponentSizeQuads, SubsectionSizeQuads, NumSubsections;
		public float[] ScaleBias; // HeightmapScaleBias: xy scale, zw offset into the heightmap texture
		public string HeightmapExport;
		public int HeightmapIndex;
		public string Material;
		public float[] WeightmapScaleBias;
		public List<int> Weightmaps = new();
		/// <summary>Layer name, weightmap index into <see cref="Weightmaps"/>, RGBA channel.</summary>
		public List<(string Layer, int Texture, int Channel)> Layers = new();
	}

	/// <summary>A VotV subAreaTransition: a trigger box that moves the player to another area (sublevel).</summary>
	public sealed class Transition
	{
		public string Name;
		/// <summary>The area it leads to: a sublevel like "sl_caves", or the main map's name for the way back.</summary>
		public string Area;
		/// <summary>World transform of the trigger box (with the actor's scale).</summary>
		public UMatrix Box;
		public float[] Extent;
	}

	public sealed class Light
	{
		/// <summary>"Point", "Spot" or "Rect".</summary>
		public string Type;
		public UMatrix Transform;
		public float[] Color; // linear 0..1 rgb
		/// <summary>
		/// Inverse-squared lights: candelas, i.e. brightness at 1 m. Legacy lights: the peak brightness (at the light) of
		/// Intensity * (1 - (d/Radius)²)^<see cref="FalloffExponent"/>. Both on Unreal's internal brightness scale.
		/// </summary>
		public float Intensity;
		/// <summary>The component's own Intensity property, in its authored units (what Blueprint SetIntensity values compare to).</summary>
		public float Authored;
		public bool InverseSquared;
		public float FalloffExponent;
		public float Radius, InnerCone, OuterCone;
		public bool Shadows;
		public string Owner;
		/// <summary>Class of <see cref="Owner"/>, e.g. "lampPost_C".</summary>
		public string OwnerClass;
	}

	/// <summary>
	/// A visible UTextRenderComponent with text (road signs, room signs, dish names). Its text faces local +X and runs
	/// along local -Y; <see cref="Transform"/> includes the component's scale.
	/// </summary>
	public sealed class TextSign
	{
		public string Owner, OwnerClass, Component, Text;
		public UMatrix Transform;
		/// <summary>WorldSize: glyph height in cm.</summary>
		public float WorldSize = 26;
		/// <summary>TextRenderColor, sRGB 0..1 rgba.</summary>
		public float[] Color = { 1f, 1f, 1f, 1f };
		/// <summary>0 left, 1 center, 2 right (EHorizTextAligment).</summary>
		public int HAlign;
		/// <summary>0 top, 1 center, 2 bottom (EVerticalTextAligment; QuadTop counts as top).</summary>
		public int VAlign = 2;
		public float XScale = 1, YScale = 1;
	}

	/// <summary>A sitBox_C seat (child actor of a chair, bench, toilet or bed): where comp_sitting puts the player.</summary>
	public sealed class Seat
	{
		public string Name;
		/// <summary>The level actor the seat belongs to (the chair prop), or the sitBox itself.</summary>
		public string Root, RootClass;
		public UMatrix Transform;
		/// <summary>sitBox @location: the seated eye/body point relative to the box (CDO 0,0,60).</summary>
		public float[] Location;
	}

	/// <summary>A dirthole_item_C (something buried, @name = list_props id) or a raked dirthole_rake_C patch (nothing).</summary>
	public sealed class DigSpot
	{
		public string Name, Class, Item;
		public UMatrix Transform;
	}

	/// <summary>An indoorAmbienceVolume_C: its Box component and the room tone it plays inside.</summary>
	public sealed class AmbienceZone
	{
		public string Name, Room, Sound, Reverb;
		public float Volume = 1, Pitch = 1;
		public float Priority = 1, VolumePriority;
		public UMatrix Box;
		public float[] Extent;
	}

	/// <summary>
	/// A USplineMeshComponent: a static mesh bent along one cubic Hermite segment (component space), e.g. the river
	/// ribbon on Landscape_0.
	/// </summary>
	public sealed class SplineMesh
	{
		public string Mesh, Owner;
		public List<string> Materials;
		public UMatrix Transform;
		public float[] StartPos, StartTangent, EndPos, EndTangent, StartScale, EndScale, StartOffset, EndOffset, UpDir;
		public float StartRoll, EndRoll;
		/// <summary>0 = X, 1 = Y, 2 = Z (ESplineMeshAxis).</summary>
		public int ForwardAxis;
		/// <summary>Equal values mean "use the mesh bounds along the forward axis".</summary>
		public float BoundaryMin, BoundaryMax;
		public bool SmoothInterpRollScale;
		public bool Collision;
	}

	/// <summary>
	/// A UDecalComponent: a box projecting its material along X onto whatever it overlaps. In UE the texture's U runs
	/// along the box's +Z and V along its +Y (DeferredDecal.usf), so Z is the image's width and Y its height.
	/// </summary>
	public sealed class Decal
	{
		public string Material, Owner, OwnerClass;
		/// <summary>The decal component's variable on its actor (grime_C's "Decal"): a translated actor binds it.</summary>
		public string Component;
		/// <summary>The "tex" a saved MaterialInstanceDynamic sets over <see cref="Material"/> (poster_C's picture), or null.</summary>
		public string Texture;
		/// <summary>The saved dynamic instance's "opacity" times its "alpha", 0..1.</summary>
		public float Opacity = 1;
		public UMatrix Transform;
		/// <summary>DecalSize: half extents in cm before the transform's scale (X is the depth). A negative one mirrors.</summary>
		public float[] Size;
		public int SortOrder;
	}

	/// <summary>cordSocket_C: <see cref="Base"/> follows the breaker's light switch; <see cref="Child"/> belongs to a portable generator.</summary>
	public sealed class Socket
	{
		public string Name;
		public UMatrix Transform;
		public bool Base, Child;
	}

	/// <summary>cord_C: its root sits where the cable leaves <see cref="Appliance"/> (the root level actor).</summary>
	public sealed class Cord
	{
		public string Name, Appliance, ApplianceClass;
		public UMatrix Transform;
		/// <summary>cordMaxLength (cm): 300 by default.</summary>
		public float MaxLength = 300;
	}

	/// <summary>A ladder actor: <see cref="Length"/> segment meshes going up from its root (100 cm apart in untitled_1).</summary>
	public sealed class Ladder
	{
		public string Name, Class;
		public UMatrix Transform;
		public int Length;
	}

	/// <summary>A VotV water volume (waterVolume_C and its variants): a box whose top is the water surface.</summary>
	public sealed class Water
	{
		public string Name, Class;
		public UMatrix Box;
		public float[] Extent;
	}

	/// <summary>
	/// A door_C sliding double door: each leaf (door_L/R and its doorshadow) slides by openDoor in the "resize" frame,
	/// L by +openDoor and R by -openDoor. A player in the sensor box opens it while active (unlocked).
	/// </summary>
	public sealed class Door
	{
		public string Name, Class, Key, Keycard;
		public bool Active, Autoclose;
		/// <summary>door_pryable_C: stuck shut until pried open with a crowbar (VotvDoor.TryPry).</summary>
		public bool Jammed;
		public UMatrix Transform, Sensor;
		public float[] SensorExtent;
		/// <summary>World-space slide of the left and right leaf when open (Unreal cm).</summary>
		public float[] SlideL, SlideR;
	}

	/// <summary>A passwordLock_C keypad: unlocks (or locks) the door whose key is <see cref="DoorKey"/>.</summary>
	public sealed class Keypad
	{
		public string Name, Key, PairKey, DoorKey, Password;
		public bool Protected;
		public UMatrix Transform;
	}

	/// <summary>
	/// A wall control: lightswitch_C (Targets = the light actors of its trigger_lightRoot) or buttons_C (Targets = the
	/// actors it triggers, e.g. garage_2).
	/// </summary>
	public sealed class Control
	{
		public string Name, Class, Key;
		public UMatrix Transform;
		public List<string> Targets = new();
	}

	/// <summary>garage_C: a skeletal roller shutter whose "Box" collision shrinks to the top as it opens.</summary>
	public sealed class Garage
	{
		public string Name, Key;
		public UMatrix Box;
		public float[] Extent;
	}

	/// <summary>A placed prop actor's gameplay data: note pages, loot.</summary>
	public sealed class Prop
	{
		public string Name, Class;
		/// <summary>Note text (pages joined by blank lines), or null.</summary>
		public string Text;
		/// <summary>list_lootTable row the container rolls, e.g. "officeCabinet_tools".</summary>
		public string Loot;
		/// <summary>One deterministic roll of <see cref="Loot"/>: "item xN" entries.</summary>
		public List<string> Items = new();
		public bool CanCollect = true;
		/// <summary>
		/// prop_C @static (never simulates: no grab, hand or stash) and @frozen or prop_wallAttachable @doStick (no physics
		/// until the player takes it: playerGrabbed_pre wakes / unsticks it). prop_C.init simulates exactly when neither is set.
		/// </summary>
		public bool Static, Frozen;
		/// <summary>prop_C @name: the list_props / list_breakableProps row ("wbox", "cubicle", "chair"), CDO-inherited.</summary>
		public string PropId;
		/// <summary>prop_C @doCastShadow, when @customShadows overrides the small/heavy setting.</summary>
		public bool? ShadowOverride;
		/// <summary>prop_container @locked (prop_container_sbox_C: sealed supply crate, smash it open); prop_safe @locked.</summary>
		public bool Locked;
		/// <summary>prop_safe @password ("" rolls 8 random digits at BeginPlay) and @objects (list_props rows opened() spawns).</summary>
		public string Password;
		public List<string> Objects;
		/// <summary>prop_emptyFillablePot @dirtLevel (a byte): dirt already in a placed empty pot.</summary>
		public int DirtLevel;
		/// <summary>prop_swinger_C hinge (docs/swinger-doors.md): ERigControlAxis letter (X/Y/Z) and pivot (@axisLocation) in the mesh's frame.</summary>
		public string HingeAxis;
		public float[] HingeLocation;
		/// <summary>@swingLimitAngle, @swingOffset, @rotateAxis and @force (mouse-drag torque only) as saved or CDO-inherited.</summary>
		public float HingeLimit, HingeOffset, HingeRotateAxis, HingeForce;
		/// <summary>@opened, @isBackwards, @isVertical (drag direction only), @isLockable (latches shut with audio_close).</summary>
		public bool HingeOpened, HingeBackwards, HingeVertical, HingeLockable;
		/// <summary>The audio_open / audio_close components' sounds (null when @hasSound is off, e.g. the cremator door).</summary>
		public string HingeOpenSound, HingeCloseSound;
		/// <summary>
		/// The swing in degrees about the Unreal local axis (MakeRotator roll/pitch/yaw sense), relative to the placed pose.
		/// open() centres the constraint on ±(@swingLimitAngle − @swingOffset) (− when @isBackwards) with a ±@swingLimitAngle
		/// limit. A lockable door latches where close() locks it (∓@swingOffset, one end); any other rests where it was placed.
		/// </summary>
		public float HingeMin => (HingeBackwards ? -1 : 1) * (HingeLimit - HingeOffset) - HingeLimit;
		public float HingeMax => HingeMin + 2 * HingeLimit;
		public float HingeClosed => HingeLockable ? (HingeBackwards ? HingeOffset : -HingeOffset) : Math.Clamp( 0, HingeMin, HingeMax );
		/// <summary>The end of the swing away from <see cref="HingeClosed"/>.</summary>
		public float HingeOpen => HingeClosed - HingeMin > HingeMax - HingeClosed ? HingeMin : HingeMax;
	}

	/// <summary>
	/// A settled VotV trash pile (actorChipPile_C): its mound mesh by enum_chipPileType, placed in the level or baked by a
	/// garbagePileSpawner_C into @spawnTrashAt / @spawnTypes.
	/// </summary>
	public sealed class GarbagePile
	{
		/// <summary>The actorChipPile_C, or the garbagePileSpawner_C that spawns it.</summary>
		public string Owner;
		public bool FromSpawner;
		public int Type;
		/// <summary>Of the mound mesh (actorChipPile's StaticMesh component).</summary>
		public UMatrix Transform;
		public string Mesh => ActorRules.ChipPileMesh( Type );
	}

	/// <summary>A trashBitsPile_C junk heap. Types are enum_trashType values (0 empty, 1 plastic .. 8 organic); amounts 0 = roll at load.</summary>
	public sealed class TrashBitsPile
	{
		public string Owner, Mesh, Key;
		public UMatrix Transform;
		public int TypeA, TypeB, Shape, AmountA, AmountB;
	}

	/// <summary>A trasher_C: scatters <see cref="Amount"/> trash props of the <see cref="Spawn"/> kinds (spawn_* flags) at BeginPlay.</summary>
	public sealed class Trasher
	{
		public string Owner;
		public UMatrix Transform;
		public int Amount;
		public float Force;
		public HashSet<string> Spawn;
	}

	/// <summary>
	/// A scene component of a machine actor (<see cref="ActorRules.MachineClasses"/>, child actors included): its use
	/// boxes, arrows, audio and lights, by name, for the map builder to wire up.
	/// </summary>
	public sealed class MachinePart
	{
		/// <summary>The level actor (e.g. "cremator_2") and its class; Owner is the actor holding the component.</summary>
		public string Root, RootClass, Owner, OwnerClass, Component, Class;
		public UMatrix Transform;
		/// <summary>BoxComponent BoxExtent (before the transform's scale), else null.</summary>
		public float[] Extent;
		/// <summary>A box on VotV's "usable" trace channel (ECC_GameTraceChannel2) that has collision.</summary>
		public bool Usable;
		/// <summary>AudioComponent: Sound path, VolumeMultiplier, PitchMultiplier.</summary>
		public string Sound;
		public float Volume = 1, Pitch = 1;
		/// <summary>PointLightComponent values (also when hidden: machines switch these on).</summary>
		public Light Light;
	}

	public List<MachinePart> MachineParts = new();
	public List<Placement> Meshes = new();
	/// <summary>Skeletal meshes drawn rigidly in their bind pose (only classes in <see cref="ActorRules.SkeletalClasses"/>).</summary>
	public List<Placement> SkeletalMeshes = new();
	public List<Door> Doors = new();
	public List<Keypad> Keypads = new();
	public List<Control> Controls = new();
	public List<Garage> Garages = new();
	public Dictionary<string, Prop> Props = new( StringComparer.OrdinalIgnoreCase );
	public List<SplineMesh> SplineMeshes = new();
	public List<Water> WaterVolumes = new();
	public List<Decal> Decals = new();
	public List<GarbagePile> GarbagePiles = new();
	public List<TrashBitsPile> TrashBits = new();
	public List<Trasher> Trashers = new();
	public List<TextSign> Texts = new();
	public List<Seat> Seats = new();
	public List<DigSpot> DigSpots = new();
	public List<AmbienceZone> AmbienceZones = new();
	/// <summary>Props with instaBreak (prop_cubicle6_11): broken at BeginPlay, so what they held falls (actor, transform).</summary>
	public List<(string Name, UMatrix Transform)> Broken = new();
	public List<Transition> Transitions = new();
	public List<Light> Lights = new();
	public List<Landscape> LandscapeComponents = new();
	public List<(string Class, string Name, UMatrix Transform)> Actors = new();
	/// <summary>cordSocket_C wall outlets (docs/brains-and-power.md §1.1).</summary>
	public List<Socket> Sockets = new();
	/// <summary>Visible cord_C plugs, each a child actor of its appliance (§1.2). Hidden wall-fixture cords are left out.</summary>
	public List<Cord> Cords = new();
	/// <summary>ladder_C and its subclasses (ladder_old_C, ladder_wood_C).</summary>
	public List<Ladder> Ladders = new();
	/// <summary>Export index of the persistent level's BSP (UModel), 0 if the level has none. See <see cref="BspReader"/>.</summary>
	public int BspModel;

	/// <summary>A placed Blueprint actor (outer Level): a Kismet preflight candidate (docs/blueprint-translation.md 3.7).</summary>
	public sealed class Blueprint
	{
		/// <summary>ClassPath: the class package's pak path, e.g. VotV/Content/objects/lightswitch.</summary>
		public string Name, Class, ClassPath;
		/// <summary>1-based export index of the actor in the map (its placed properties seed the VM instance).</summary>
		public int Export;
		public UMatrix Transform;
		/// <summary>Level actors its placed object properties name (top level and arrays), e.g. a light root's lamps.</summary>
		public List<string> Refs = new();
		/// <summary>Its scene components by SCS variable (the VM's component effects move, collide and sound through them).</summary>
		public List<Part> Parts = new();
	}

	/// <summary>A placed Blueprint actor's scene component, as the map stores it (template values inherited).</summary>
	public sealed class Part
	{
		/// <summary>SCS variable, component class, and the variable of its attach parent (null at the root).</summary>
		public string Var, Class, Parent;
		public UMatrix World;
		/// <summary>RelativeLocation (Unreal cm, in the parent's space) and RelativeRotation (pitch, yaw, roll degrees).</summary>
		public float[] Relative, Rotation;
		/// <summary>Shapes: box half extent; sphere (r, r, r); capsule (r, r, half height). Null otherwise.</summary>
		public float[] Extent;
		/// <summary>Shapes: collision that blocks players (the rest only overlap or ignore).</summary>
		public bool Blocks;
		/// <summary>AudioComponent: its Sound asset path and multipliers.</summary>
		public string Sound;
		public float Volume = 1, Pitch = 1;
	}
	public List<Blueprint> Blueprints = new();
	/// <summary>Actors the map builder runs in the Kismet VM (set before meshes are built); their meshes stay out of merged cells.</summary>
	public HashSet<string> Interpreted = new( StringComparer.OrdinalIgnoreCase );

	/// <summary>
	/// droneSpline_C's SplineComponent (spline_2 in untitled_1): world-space points with their arrive/leave tangents
	/// (Unreal cm, one InVal apart), from off the map (0) down to above the drop pad (last). Empty if the level has none.
	/// </summary>
	public List<(float[] Position, float[] Arrive, float[] Leave)> DroneSpline = new();
}

/// <summary>
/// VotV's laptop store (main/datatables/list_store, struct_store): price, the list_props id it delivers, its
/// enum_shopCats tab and subcategory. ui_laptop.makeAnOrder spends the cart's price; drone.compileOrder spawns
/// prop_C rows as @asProp (or the row name with @parseRowNameToObject) and other classes by the row name.
/// </summary>
public sealed class VotvStore
{
	public sealed record Item( string Id, string PropId, int Price, int Category, string Subcategory, int Size );

	/// <summary>enum_shopCats DisplayNameMap (NewEnumerator7 is unused; 8 "fav" and 9 "all" have no rows).</summary>
	public static readonly Dictionary<int, string> Categories = new()
	{
		[0] = "food", [1] = "tools", [2] = "misc", [3] = "decorations", [4] = "storage", [5] = "machines", [6] = "essentials",
		[10] = "upgrades", [11] = "seasonal",
	};

	public Dictionary<string, Item> Items { get; } = new( StringComparer.OrdinalIgnoreCase );
	public string Warning { get; private set; }
	/// <summary>Rows left out of <see cref="Items"/> because buying them does nothing yet (<see cref="Unported"/>).</summary>
	public int Hidden { get; private set; }

	/// <summary>
	/// Rows whose Blueprint is a machine or tool for a system this mount lacks and which have no other behaviour (docs/store-parity.md).
	/// Dropping them here keeps them out of the laptop list and out of VotvReceiver.HostOrder's lookup.
	/// </summary>
	static readonly HashSet<string> Unported = new( StringComparer.OrdinalIgnoreCase )
	{
		// shortcut: hidden until waste processing (woodchipper_C chip/dropTrash) is ported, remove the row when it is
		"woodchipper",
		// shortcut: hidden until base construction (customWall_unfinished_C, list_customwalls) is ported, remove the row when it is
		"wallbuilder",
		// shortcut: hidden until battery charging (prop_batts charge, powered charger slots) is ported, remove the rows when it is
		"batteryCharger", "carbatteryCharger",
		// shortcut: hidden until the 3D printer (3dPrinterProcessor mesh printing) is ported, remove the rows when it is
		"printer", "printer_d",
		// shortcut: hidden until composting (prop_compostBucket_C checkFert) is ported, remove the row when it is
		"compostB",
	};

	static readonly System.Runtime.CompilerServices.ConditionalWeakTable<UnrealPak, VotvStore> Cache = new();
	public static VotvStore For( UnrealPak pak ) => Cache.GetValue( pak, Load );

	static VotvStore Load( UnrealPak pak )
	{
		var store = new VotvStore();
		try
		{
			var pkg = new UnrealPackage( pak, "VotV/Content/main/datatables/list_store" );
			var r = pkg.ExportReader( pkg.FindExport( "DataTable" ) ?? throw new InvalidOperationException( "no DataTable" ) );
			PropertyReader.ReadTagged( pkg, r );
			PropertyReader.SkipObjectGuid( r );
			for ( var count = r.I32(); count > 0; count-- )
			{
				var id = pkg.Name( r );
				var start = r.Position;
				var texts = VotvCatalog.TextFields( pkg, r );
				r.Position = start;
				var row = PropertyReader.ReadTagged( pkg, r );
				if ( Unported.Contains( id ) ) { store.Hidden++; continue; }
				T F<T>( string prefix, T fallback = default ) => row.FirstOrDefault( kv => kv.Key.StartsWith( prefix, StringComparison.Ordinal ) ).Value is T v ? v : fallback;
				var cls = F<ObjectRef>( "object_" ) is { Index: not 0 } o ? pkg.ObjectName( o.Index ) : null;
				var asProp = F<string>( "asProp_" );
				var prop = cls != "prop_C" || F( "parseRowNameToObject_", false ) ? id : asProp is null or "None" ? id : asProp;
				var category = F<string>( "category_" ) is { } c && c.LastIndexOf( "NewEnumerator", StringComparison.Ordinal ) is var at && at >= 0
					&& int.TryParse( c[(at + "NewEnumerator".Length)..], out var n ) ? n : 0;
				store.Items[id] = new Item( id, prop, Math.Max( 0, F( "price_", 0 ) ), category,
					texts.FirstOrDefault( t => t.Key.StartsWith( "subcategory_" ) ).Value ?? "", Math.Max( 1, F( "size_", 1 ) ) );
			}
		}
		catch ( Exception ex ) { store.Warning = $"list_store: {ex.Message}"; }
		return store;
	}

	/// <summary>Most cart size (struct_store size) one order holds: ui_laptop shows "N/50".</summary>
	public const int MaxCart = 50;
}

/// <summary>
/// What VotV's Blueprints do to level actors at BeginPlay that a static snapshot of the .umap can't see. Each rule cites
/// the bytecode it mirrors (tools/kismet-dump). Pass 2 translators (door_C, lightswitch_C, powerblock2 levers...) add
/// rows here instead of special-casing names in the map builder.
/// </summary>
public static class ActorRules
{
	public enum Rule
	{
		/// <summary>Spawned as placed.</summary>
		Keep,
		/// <summary>The actor destroys itself: drop its meshes, collision and lights.</summary>
		Remove,
		/// <summary>The actor hides its visuals (keeps whatever collision it has).</summary>
		HideVisuals,
		/// <summary>SetActorEnableCollision(false): drawn, never blocks.</summary>
		NoCollision,
	}

	/// <summary>Actor class rules (the class of the level actor that owns the component).</summary>
	public static readonly Dictionary<string, (Rule Rule, string Why)> Classes = new( StringComparer.OrdinalIgnoreCase )
	{
		// ExecuteUbergraph_garbagePileSpawner: spawns actorChipPile_C at each @spawnTrashAt, then K2_DestroyActor. Its 837
		// hidden "garbageCollider" meshes were kept as invisible walls and overlapped real props in the base.
		["garbagePileSpawner_C"] = (Rule.Remove, "BeginPlay spawns actorChipPile_C piles, then K2_DestroyActor"),
		// Placed piles are rebuilt from WorldData.GarbagePiles as VotvGarbagePile; their own meshes are a NoCollision
		// mound and a hidden garbageCollider.
		["actorChipPile_C"] = (Rule.Remove, "rebuilt as a VotvGarbagePile (WorldData.GarbagePiles)"),
		// Junk heaps you pull items out of: rebuilt as VotvTrashBits (WorldData.TrashBits), not inert scenery.
		["trashBitsPile_C"] = (Rule.Remove, "rebuilt as a VotvTrashBits (WorldData.TrashBits)"),
		// ExecuteUbergraph_trigger_spawnProp @15..388: every @StaticMesh material becomes "invisible"; the real prop spawns
		// from the trigger later. These previews were the three paper aliens outside the garage door (trigger_paperalien_1..3).
		["trigger_spawnProp_C"] = (Rule.HideVisuals, "BeginPlay sets every preview material to 'invisible'"),
		// arirShipAppear / arirShip_tower: BeginPlay SetScalarParameterValueOnMaterials('alpha', 0) until the event runs.
		["arirShipAppear_C"] = (Rule.HideVisuals, "BeginPlay sets material alpha to 0"),
		["arirShip_tower_C"] = (Rule.HideVisuals, "BeginPlay sets material alpha to 0"),
		["arirShipVanishing_C"] = (Rule.HideVisuals, "event effect, shown only while the event runs"),
		// ExecuteUbergraph_batchSpawner_waterlocker @68: SetActorEnableCollision(false) until runTrigger spawns the batch.
		["batchSpawner_waterlocker_C"] = (Rule.NoCollision, "BeginPlay SetActorEnableCollision(false)"),
	};

	/// <summary>
	/// Components of a root actor class hidden at BeginPlay, by name ("*" suffix = prefix match). Child actors spawned by
	/// a listed ChildActorComponent (e.g. the ATV's digitalMap) are hidden with it.
	/// </summary>
	public static readonly Dictionary<string, string[]> HiddenComponents = new( StringComparer.OrdinalIgnoreCase )
	{
		// ATV.updUpgrades (called from BeginPlay) shows module_* only for upgrades in @modules (empty by default), hides the
		// digitalMap child actor unless hasMap, and updTires shows spareTire only with hasSpareTire; the headlights
		// (light_L/R, PointLight/1) follow @lights, off until the engine starts.
		["ATV_C"] = new[] { "module_*", "spareTire", "digitalMap", "light_L", "light_R", "PointLight", "PointLight1" },
	};

	public static Rule For( string actorClass ) => actorClass is not null && Classes.TryGetValue( actorClass, out var r ) ? r.Rule : Rule.Keep;

	public static bool HidesComponent( string rootClass, string component )
	{
		if ( rootClass is null || component is null || !HiddenComponents.TryGetValue( rootClass, out var names ) ) return false;
		foreach ( var n in names )
			if ( n.EndsWith( '*' ) ? component.StartsWith( n[..^1], StringComparison.OrdinalIgnoreCase ) : component.Equals( n, StringComparison.OrdinalIgnoreCase ) )
				return true;
		return false;
	}

	/// <summary>
	/// What the player may do with a prop_C (docs/grab-and-drives.md), from its @static flag and its list_props row.
	/// Grab: lookAt / useAction@2620 grab anything simulating (a frozen or stuck one wakes first), so all but @static.
	/// Drag: pickupObject@101065 sends heavy_ to the heavy drag. Hold: Hold Object@2126/2186 wants canHold_ and not heavy_.
	/// Collect: propInventory.addObject@707/752 wants canCollect_ and not heavy_ (and the volume to fit, checked at run time).
	/// </summary>
	public static (bool Grab, bool Drag, bool Hold, bool Collect) PropRules( bool isStatic, bool heavy, bool canHold, bool canCollect )
		=> (!isStatic, !isStatic && heavy, !isStatic && !heavy && canHold, !isStatic && !heavy && canCollect);

	/// <summary>The base station a mesh is (the map builder adds VotvComputer to it), or null.</summary>
	public static string Station( string mesh, string owner ) => mesh.Split( '/' ).Last().ToLowerInvariant() switch
	{
		"ads_1_coords" => "Coordinates", "ads_1_download" => "Download",
		"ads_1_comp" => "Processing", "ads_1_playback" => "Playback",
		"ads_1_console" => "Terminal", "ads_1_radar" => "Radar",
		"powerblock2" => "Power",
		"drive2" when owner?.StartsWith( "prop_drive", StringComparison.OrdinalIgnoreCase ) == true => "Drive",
		// droneconsole2_consolebody is no station: droneConsole_C is a machine (VotvDroneConsole) and drives sell from the pad.
		"newpc_pc_monitor" => "PC", _ => null
	};

	/// <summary>lib_getFunc.getChipPileType: enum_chipPileType (NewEnumerator0..13) to its mound mesh and a short name.</summary>
	static readonly (string Mesh, string Name)[] ChipPiles =
	{
		("2/newchippile_pileMetal", "metal"), ("2/newchippile_pilePaper", "paper"), ("2/newchippile_pilePlastic", "plastic"),
		("2/newchippile_pileWood", "wood"), ("2/newchippile_pileElec", "electronic"), ("chipPiles_gore", "gore"),
		("2/newchippile_pileOrganic", "organic"), ("2/newchippile_pileRubber", "rubber"), ("2/newchippile_pileGlass", "glass"),
		("chipPiles_dirt", "dirt"), ("chipPiles_ash", "ash"), ("chipPiles_coal", "coal"), ("chipPiles_wetConcrete", "wet concrete"),
		("chipPiles_leaves", "leaves"),
	};

	public static string ChipPileMesh( int type ) => "/Game/meshes/chipsPile/" + ChipPiles[Math.Clamp( type, 0, ChipPiles.Length - 1 )].Mesh;
	public static string ChipPileName( int type ) => ChipPiles[Math.Clamp( type, 0, ChipPiles.Length - 1 )].Name;

	/// <summary>Owner classes whose SkeletalMeshComponents are drawn as rigid bind-pose models (rest pose = closed/idle).</summary>
	public static readonly HashSet<string> SkeletalClasses = new( StringComparer.OrdinalIgnoreCase ) { "garage_C", "buttons_C", "drone_C" };

	/// <summary>Level actor classes whose components are kept as <see cref="WorldData.MachineParts"/>.</summary>
	public static readonly HashSet<string> MachineClasses = new( StringComparer.OrdinalIgnoreCase )
	{
		"cremator_C", "cargoLift_C", "prop_microwave_C", "sink_C", "toilet_C", "locker_C", "locker_personal_C",
		"drone_C", "droneConsole_C", "droneSellLocation_C",
		// Wave 1C: tower control panels (fusesRoot / panel billboards) and the log tape recorder.
		"coordRadarDish_C", "radiotower_C", "wallunit_tapes_C",
	};

	/// <summary>Actor classes whose box component is a swimmable water volume.</summary>
	public static readonly HashSet<string> WaterClasses = new( StringComparer.OrdinalIgnoreCase )
	{
		"waterVolume_C", "waterVolume_dirty_C", "waterVolume_black_C", "waterVolume_blood_C", "waterVolume_basementFlooder_C",
	};

	public static bool IsLadder( string cls ) => cls is "ladder_C" or "ladder_old_C" or "ladder_wood_C";
}

/// <summary>
/// Reads a cooked .umap: StaticMeshComponents (with Blueprint template defaults), instanced static meshes and landscape
/// components, with world transforms from the component attachment chain.
/// </summary>
public sealed class WorldReader
{
	readonly UnrealPak _pak;
	readonly UnrealPackage _pkg;
	readonly Dictionary<int, PropertyBag> _props = new();
	readonly Dictionary<int, Frame> _world = new();
	readonly Dictionary<string, UnrealPackage> _templatePackages = new( StringComparer.OrdinalIgnoreCase );
	readonly Dictionary<string, PropertyBag> _templateProps = new();
	public List<string> Warnings { get; } = new();

	public WorldReader( UnrealPak pak, UnrealPackage pkg )
	{
		_pak = pak;
		_pkg = pkg;
	}

	static readonly HashSet<string> MeshComponents = new() { "StaticMeshComponent", "InstancedStaticMeshComponent", "HierarchicalInstancedStaticMeshComponent", "FoliageInstancedStaticMeshComponent" };

	public WorldData Read()
	{
		var data = new WorldData();
		for ( var i = 0; i < _pkg.Exports.Count; i++ )
		{
			var e = _pkg.Exports[i];
			var index = i + 1;
			try
			{
				if ( IsMeshComponent( e ) ) ReadMeshComponent( index, data );
				else if ( e.ClassName == "SplineMeshComponent" ) ReadSplineMesh( index, data );
				else if ( e.ClassName == "LandscapeComponent" ) ReadLandscape( index, data );
				else if ( e.ClassName == "DecalComponent" ) ReadDecal( index, data );
				else if ( ActorRules.WaterClasses.Contains( e.ClassName ) ) ReadWater( index, data );
				else if ( e.ClassName == "SkeletalMeshComponent" ) ReadSkeletalMesh( index, data );
				else if ( e.ClassName == "Model" && e.OuterIndex > 0 && _pkg.Exports[e.OuterIndex - 1].ClassName == "Level" ) data.BspModel = index;
				// Area transitions, spawn and event markers, the sleep camera and the sub-area's authored pawn.
				else if ( e.ClassName is "subAreaTransition_C" or "PlayerStart" or "CameraActor" or "caveSplineMaster_C" or "mainPlayer_C" || e.ClassName.StartsWith( "cheat_place" )
					|| (e.ClassName is "wMannequinSpawn_C" or "mannequinTp_C") && ClassOf( e.OuterIndex ) == "Level" )
					data.Actors.Add( (e.ClassName, e.ObjectName, ActorTransform( index )) );

				if ( e.ClassName == "subAreaTransition_C" ) ReadTransition( index, data );
				if ( e.ClassName is "PointLightComponent" or "SpotLightComponent" or "RectLightComponent" ) ReadLight( index, data );
				if ( e.ClassName is "door_C" or "door_pryable_C" ) ReadDoor( index, data );
				else if ( e.ClassName == "passwordLock_C" ) ReadKeypad( index, data );
				else if ( e.ClassName is "lightswitch_C" or "buttons_C" ) ReadControl( index, data );
				else if ( e.ClassName == "garage_C" ) ReadGarage( index, data );
				else if ( e.ClassName == "garbagePileSpawner_C" ) ReadPileSpawner( index, data );
				else if ( e.ClassName == "actorChipPile_C" && ClassOf( e.OuterIndex ) == "Level" ) ReadChipPile( index, data );
				else if ( e.ClassName == "trashBitsPile_C" && ClassOf( e.OuterIndex ) == "Level" ) ReadTrashBits( index, data );
				else if ( e.ClassName == "trasher_C" && ClassOf( e.OuterIndex ) == "Level" ) ReadTrasher( index, data );
				else if ( e.ClassName.StartsWith( "prop", StringComparison.OrdinalIgnoreCase ) && ClassOf( e.OuterIndex ) == "Level" ) ReadProp( index, data );
				else if ( e.ClassName == "TextRenderComponent" ) ReadTextRender( index, data );
				else if ( e.ClassName == "sitBox_C" ) ReadSeat( index, data );
				else if ( e.ClassName.StartsWith( "dirthole_item", StringComparison.Ordinal ) || e.ClassName == "dirthole_rake_C" ) ReadDigSpot( index, data );
				else if ( e.ClassName == "indoorAmbienceVolume_C" ) ReadAmbience( index, data );
				else if ( e.ClassName == "dish_C" && Props( index ).Get<int>( "index", 0 ) is var dish ) _dishNames[dish] = InheritedText( index, "nameDish" );
				else if ( e.ClassName == "cordSocket_C" ) data.Sockets.Add( new WorldData.Socket
				{
					Name = e.ObjectName, Transform = ActorTransform( index ), Base = InheritedValue( index, "baseSocket", false ),
					Child = Props( index ).Get<ObjectRef>( "ParentComponent" ).Index > 0,
				} );
				else if ( e.ClassName == "cord_C" ) ReadCord( index, data );
				else if ( ActorRules.IsLadder( e.ClassName ) )
					data.Ladders.Add( new WorldData.Ladder { Name = e.ObjectName, Class = e.ClassName, Transform = ActorTransform( index ), Length = InheritedValue( index, "length", 2 ) } );
				ReadWorldControl( index, data );
				if ( MachinePartClasses.Contains( e.ClassName ) ) ReadMachinePart( index, data );
				if ( e.ClassName == "SplineComponent" && ClassOf( e.OuterIndex ) == "droneSpline_C" ) ReadDroneSpline( index, data );
				if ( e.ClassIndex < 0 && _pkg.ClassName( e.ClassIndex ) == "BlueprintGeneratedClass" && ClassOf( e.OuterIndex ) == "Level" && !e.ObjectName.Contains( "_GEN_VARIABLE_" ) ) ReadBlueprint( index, data ); // last: a throw here skips only this (not child-actor templates)
			}
			catch ( Exception ex )
			{
				if ( Warnings.Count < 50 ) Warnings.Add( $"{e.ClassName} {e.ObjectName}: {ex.Message}" );
			}
		}
		ResolveDishNames( data );
		return data;
	}

	bool IsMeshComponent( UnrealPackage.Export e )
	{
		if ( MeshComponents.Contains( e.ClassName ) ) return true;
		// Blueprint subclasses of mesh components keep the engine class as their super, which we can't see cheaply
		return false;
	}

	void ReadMeshComponent( int index, WorldData data )
	{
		var props = Props( index );
		var meshPath = ResolvePath( index, "StaticMesh" );
		if ( meshPath is null ) return;
		var e = _pkg.Exports[index - 1];
		// The anti-gravity trigger shows its warp effect only while the event runs.
		if ( meshPath.EndsWith( "/warparrow_appear", StringComparison.OrdinalIgnoreCase )
			&& _pkg.ObjectName( e.OuterIndex )?.StartsWith( "trigger_agrav", StringComparison.OrdinalIgnoreCase ) == true ) return;
		var (_, root) = Owners( index );
		var ownerClass = ClassOf( e.OuterIndex );
		var rule = ActorRules.For( ownerClass );
		if ( rule == ActorRules.Rule.Remove || HiddenAtBeginPlay( index, root ) || InstaBreak( root ) ) return;
		// A cord's plug head is rebuilt as VotvPowerCord's grabbable plug.
		if ( ownerClass == "cord_C" && e.ObjectName == "head" ) return;
		// Hidden components still collide in Unreal, so keep them as invisible blockers
		var visible = !Hidden( index ) && !ActorHidden( e.OuterIndex ) && rule != ActorRules.Rule.HideVisuals;
		var collision = rule != ActorRules.Rule.NoCollision && BlocksPlayers( index );
		// Hidden render meshes (e.g. garbagePileSpawner previews) are swapped out by Blueprints at runtime; only dedicated
		// collider meshes and engine shapes used as invisible walls should block when nothing is drawn.
		if ( !visible && collision ) collision = IsColliderMesh( meshPath );
		if ( !visible && !collision ) return;

		var world = World( index );
		var placement = new WorldData.Placement
		{
			Mesh = meshPath,
			Owner = _pkg.ObjectName( e.OuterIndex ),
			OwnerClass = ownerClass,
			Component = e.ObjectName,
			Root = _pkg.ObjectName( root ),
			Materials = OverrideMaterials( index ),
			Collision = collision,
			Visible = visible,
			CastShadow = InheritedValue( index, "CastShadow", true ) && InheritedValue( index, "bCastDynamicShadow", true ),
		};
		ReadBody( index, e.OuterIndex, placement );

		if ( e.ClassName == "StaticMeshComponent" )
		{
			placement.Transforms.Add( world );
		}
		else
		{
			foreach ( var instance in ReadInstances( index, props ) )
				placement.Transforms.Add( instance.Then( world ) );
		}

		if ( placement.Transforms.Count > 0 ) data.Meshes.Add( placement );
	}

	string ClassOf( int index ) => index > 0 ? _pkg.Exports[index - 1].ClassName : null;

	/// <summary>
	/// The actor owning a component (its outer) and the level actor it belongs to: a child actor's ParentComponent is a
	/// ChildActorComponent of another actor, followed until an actor placed in the level directly.
	/// </summary>
	(int Actor, int Root) Owners( int componentIndex )
	{
		var actor = _pkg.Exports[componentIndex - 1].OuterIndex;
		var root = actor;
		for ( var depth = 0; root > 0 && depth < 8; depth++ )
		{
			var parent = Props( root ).Get<ObjectRef>( "ParentComponent" ).Index;
			if ( parent <= 0 ) break;
			root = _pkg.Exports[parent - 1].OuterIndex;
		}
		return (actor, root);
	}

	/// <summary>
	/// Whether the root actor's Blueprint hides this component at BeginPlay (<see cref="ActorRules.HiddenComponents"/>):
	/// the component or anything it is attached under, including the ChildActorComponent that spawned its actor.
	/// </summary>
	bool HiddenAtBeginPlay( int index, int root )
	{
		var rootClass = ClassOf( root );
		if ( rootClass is null || !ActorRules.HiddenComponents.ContainsKey( rootClass ) ) return false;
		for ( var (i, depth) = (index, 0); i > 0 && depth < 32; i = Props( i ).Get<ObjectRef>( "AttachParent" ).Index, depth++ )
			if ( ActorRules.HidesComponent( rootClass, _pkg.Exports[i - 1].ObjectName ) ) return true;
		return false;
	}

	void ReadSplineMesh( int index, WorldData data )
	{
		var meshPath = ResolvePath( index, "StaticMesh" );
		if ( meshPath is null ) return;
		var e = _pkg.Exports[index - 1];
		var rule = ActorRules.For( ClassOf( e.OuterIndex ) );
		if ( rule is ActorRules.Rule.Remove or ActorRules.Rule.HideVisuals || Hidden( index ) || ActorHidden( e.OuterIndex ) ) return;
		var p = Props( index ).Struct( "SplineParams" ) ?? Inherited<PropertyBag>( index, "SplineParams" ) ?? new PropertyBag();
		float[] V( string name, float[] fallback ) => p.Get<float[]>( name ) ?? fallback;
		data.SplineMeshes.Add( new WorldData.SplineMesh
		{
			Mesh = meshPath,
			Owner = _pkg.ObjectName( e.OuterIndex ),
			Materials = OverrideMaterials( index ),
			Transform = World( index ),
			StartPos = V( "StartPos", new float[3] ),
			StartTangent = V( "StartTangent", new[] { 100f, 0, 0 } ),
			EndPos = V( "EndPos", new[] { 100f, 0, 0 } ),
			EndTangent = V( "EndTangent", new[] { 100f, 0, 0 } ),
			StartScale = V( "StartScale", new[] { 1f, 1f } ),
			EndScale = V( "EndScale", new[] { 1f, 1f } ),
			StartOffset = V( "StartOffset", new float[2] ),
			EndOffset = V( "EndOffset", new float[2] ),
			StartRoll = p.Get( "StartRoll", 0f ),
			EndRoll = p.Get( "EndRoll", 0f ),
			UpDir = Inherited<float[]>( index, "SplineUpDir" ) ?? new[] { 0f, 0f, 1f },
			ForwardAxis = InheritedValue( index, "ForwardAxis", "" ) switch { var a when a.EndsWith( "::Y" ) => 1, var a when a.EndsWith( "::Z" ) => 2, _ => 0 },
			BoundaryMin = InheritedValue( index, "SplineBoundaryMin", 0f ),
			BoundaryMax = InheritedValue( index, "SplineBoundaryMax", 0f ),
			SmoothInterpRollScale = InheritedValue( index, "bSmoothInterpRollScale", false ),
			Collision = rule != ActorRules.Rule.NoCollision && BlocksPlayers( index ),
		} );
	}

	void ReadDecal( int index, WorldData data )
	{
		var e = _pkg.Exports[index - 1];
		var ownerClass = ClassOf( e.OuterIndex );
		if ( Hidden( index ) || ActorHidden( e.OuterIndex ) ) return;
		if ( ActorRules.For( ownerClass ) is ActorRules.Rule.Remove or ActorRules.Rule.HideVisuals || HiddenAtBeginPlay( index, Owners( index ).Root ) ) return;
		var decal = new WorldData.Decal
		{
			Owner = _pkg.ObjectName( e.OuterIndex ),
			OwnerClass = ownerClass,
			Component = e.ObjectName,
			Transform = World( index ),
			Size = Inherited<float[]>( index, "DecalSize" ) ?? new[] { 128f, 256f, 256f },
			SortOrder = InheritedValue( index, "SortOrder", 0 ),
		};
		ReadDecalMaterial( index, decal );
		if ( decal.Material is not null ) data.Decals.Add( decal );
	}

	/// <summary>
	/// DecalMaterial from the export or its archetype chain. In a placed Blueprint it is a MaterialInstanceDynamic saved
	/// in the level: keep what it overrides, then follow its Parent to the material asset.
	/// </summary>
	void ReadDecalMaterial( int index, WorldData.Decal decal )
	{
		if ( !Props( index ).TryGetValue( "DecalMaterial", out var own ) )
		{
			var template = _pkg.Exports[index - 1].TemplateIndex;
			decal.Material = template < 0 ? TemplateValue( _pkg, template, "DecalMaterial", 0,
				( pkg, value ) => value is ObjectRef o ? MaterialPath( pkg, o.Index ) : null ) : null;
			return;
		}
		if ( own is not ObjectRef material ) return;
		float? opacity = null, alpha = null;
		var i = material.Index;
		for ( var depth = 0; i > 0 && depth < 8; i = Props( i ).Get<ObjectRef>( "Parent" ).Index, depth++ )
		{
			foreach ( var (name, value) in InstanceParameters( i, "TextureParameterValues" ) )
				if ( name == "tex" && value is ObjectRef { Index: < 0 } texture ) decal.Texture ??= _pkg.ImportPackagePath( texture.Index );
			foreach ( var (name, value) in InstanceParameters( i, "ScalarParameterValues" ) )
			{
				if ( name == "opacity" && value is float o ) opacity ??= o;
				if ( name == "alpha" && value is float a ) alpha ??= a;
			}
		}
		decal.Material = ObjectPath( i );
		decal.Opacity = Math.Clamp( (opacity ?? 1) * (alpha ?? 1), 0, 1 );
	}

	IEnumerable<(string Name, object Value)> InstanceParameters( int index, string array ) =>
		Props( index ).Array( array ).OfType<PropertyBag>()
			.Select( p => (p.Struct( "ParameterInfo" )?.Get<string>( "Name" ), p.Get<object>( "ParameterValue" )) );

	/// <summary>A visible cord_C child actor and the appliance whose ChildActorComponent spawned it.</summary>
	void ReadCord( int index, WorldData data )
	{
		if ( ActorHidden( index ) ) return; // wall signs, torch holders, trophies: hidden, collisionless cords
		var parent = Props( index ).Get<ObjectRef>( "ParentComponent" ).Index;
		if ( parent <= 0 ) return;
		var appliance = _pkg.Exports[parent - 1].OuterIndex;
		data.Cords.Add( new WorldData.Cord
		{
			Name = _pkg.Exports[index - 1].ObjectName,
			Appliance = _pkg.ObjectName( appliance ),
			ApplianceClass = ClassOf( appliance ),
			Transform = ActorTransform( index ),
			MaxLength = InheritedValue( index, "cordMaxLength", InheritedValue( appliance, "cordMaxLength", 300f ) ),
		} );
	}

	/// <summary>A water actor's "Box" component: the swimmable volume, its top the surface.</summary>
	void ReadWater( int index, WorldData data )
	{
		var box = Props( index ).Get<ObjectRef>( "Box" ).Index;
		if ( box <= 0 ) return;
		data.WaterVolumes.Add( new WorldData.Water
		{
			Name = _pkg.Exports[index - 1].ObjectName,
			Class = _pkg.Exports[index - 1].ClassName,
			Box = World( box ),
			Extent = Inherited<float[]>( box, "BoxExtent" ) ?? new[] { 32f, 32f, 32f },
		} );
	}

	/// <summary>
	/// PerInstanceSMData sits after the component's native data as a bulk array of FMatrix (64 bytes each). Its offset
	/// depends on LOD/lightmap data we don't parse, so look for the bulk array header with the expected element size.
	/// </summary>
	List<UMatrix> ReadInstances( int index, PropertyBag props )
	{
		var r = _pkg.ExportReader( _pkg.Exports[index - 1] );
		PropertyReader.ReadTagged( _pkg, r );
		var start = r.Position;
		var list = new List<UMatrix>();
		var expected = props.Array( "SortedInstances" ).Count;

		for ( var pos = start; pos + 8 <= r.Length; pos++ )
		{
			r.Position = pos;
			if ( r.I32() != 64 ) continue;
			var count = r.I32();
			if ( count < 0 || r.Position + (long)count * 64 > r.Length ) continue;
			if ( expected > 0 && count != expected ) continue;
			for ( var i = 0; i < count; i++ ) list.Add( UMatrix.FromFMatrix( r ) );
			return list;
		}
		return list;
	}

	void ReadLandscape( int index, WorldData data )
	{
		var props = Props( index );
		var heightmap = props.Get<ObjectRef>( "HeightmapTexture" );
		if ( heightmap.Index <= 0 ) return;
		data.LandscapeComponents.Add( new WorldData.Landscape
		{
			Transform = World( index ),
			SectionBaseX = props.Get( "SectionBaseX", 0 ),
			SectionBaseY = props.Get( "SectionBaseY", 0 ),
			ComponentSizeQuads = props.Get( "ComponentSizeQuads", 0 ),
			SubsectionSizeQuads = props.Get( "SubsectionSizeQuads", props.Get( "ComponentSizeQuads", 0 ) ),
			NumSubsections = props.Get( "NumSubsections", 1 ),
			ScaleBias = props.Get<float[]>( "HeightmapScaleBias" ),
			HeightmapIndex = heightmap.Index,
			Material = ObjectPath( props.Get<ObjectRef>( "OverrideMaterial" ).Index ) ?? MaterialPath( props.Array( "MaterialInstances" ).OfType<ObjectRef>().FirstOrDefault().Index ),
			WeightmapScaleBias = props.Get<float[]>( "WeightmapScaleBias" ),
			Weightmaps = props.Array( "WeightmapTextures" ).OfType<ObjectRef>().Select( r => r.Index ).ToList(),
			Layers = props.Array( "WeightmapLayerAllocations" ).OfType<PropertyBag>().Select( a => (
				_pkg.ObjectName( a.Get<ObjectRef>( "LayerInfo" ).Index ) ?? "",
				(int)a.Get<byte>( "WeightmapTextureIndex" ),
				(int)a.Get<byte>( "WeightmapTextureChannel" ) ) ).ToList(),
		} );
	}

	/// <summary>
	/// BodyInstance physics flags, each field instance-first then from the template (instances save only what they change).
	/// Respects prop_C.init (static || frozen disables physics) and prop_wallAttachable_C (doStick keeps wall signs/clocks/frames
	/// stuck to the wall instead of dropping them onto the floor).
	/// </summary>
	void ReadBody( int index, int actor, WorldData.Placement placement )
	{
		var own = Props( index ).Struct( "BodyInstance" );
		var template = _pkg.Exports[index - 1].TemplateIndex;
		var inherited = template < 0 ? TemplateProps( _pkg, template, 0 )?.Struct( "BodyInstance" ) : null;
		T Field<T>( string name, T fallback ) => own is not null && own.TryGetValue( name, out var v ) && v is T a ? a
			: inherited is not null && inherited.TryGetValue( name, out var w ) && w is T b ? b : fallback;
		var pinned = actor > 0 && (InheritedValue( actor, "static", false )
			|| InheritedValue( actor, "frozen", false )
			|| InheritedValue( actor, "doStick", false ));
		placement.SimulatePhysics = !pinned && Field( "bSimulatePhysics", false );
		if ( Field( "bOverrideMass", false ) ) placement.MassKg = Field( "MassInKgOverride", 0f );
	}

	/// <summary>Package path of a material; instances living in the package (landscape MICs) resolve through their Parent.</summary>
	string MaterialPath( int index ) => MaterialPath( _pkg, index );

	string MaterialPath( UnrealPackage pkg, int index )
	{
		for ( var depth = 0; index > 0 && depth < 8; depth++ )
			index = (pkg == _pkg ? Props( index ) : TemplatePropsOf( pkg, index )).Get<ObjectRef>( "Parent" ).Index;
		return index < 0 ? pkg.ImportPackagePath( index ) : null;
	}

	/// <summary>OverrideMaterials of the component, else of its archetype chain, resolved in the package that sets them.</summary>
	List<string> OverrideMaterials( int index )
	{
		List<string> Paths( UnrealPackage pkg, object value ) => (value as List<object> ?? new()).Select( m => m is ObjectRef o ? MaterialPath( pkg, o.Index ) : null ).ToList();
		if ( Props( index ).TryGetValue( "OverrideMaterials", out var own ) ) return Paths( _pkg, own );
		var template = _pkg.Exports[index - 1].TemplateIndex;
		return (template < 0 ? TemplateValue( _pkg, template, "OverrideMaterials", 0, Paths ) : null) ?? new();
	}

	bool Hidden( int index ) => InheritedValue( index, "bHiddenInGame", false ) || !InheritedValue( index, "bVisible", true );

	static bool IsColliderMesh( string meshPath ) =>
		meshPath.Contains( "coll", StringComparison.OrdinalIgnoreCase ) || meshPath.StartsWith( "/Engine/BasicShapes/", StringComparison.OrdinalIgnoreCase );

	/// <summary>An actor's "Actor Hidden In Game", from the instance or its class defaults.</summary>
	bool ActorHidden( int actorIndex ) => actorIndex > 0 && InheritedValue( actorIndex, "bHidden", false );

	/// <summary>Placed light components with values from their Blueprint templates (Unreal's defaults otherwise).</summary>
	void ReadLight( int index, WorldData data )
	{
		var e = _pkg.Exports[index - 1];
		var owner = _pkg.ObjectName( e.OuterIndex ) ?? "";
		if ( owner.StartsWith( "mainPlayer" ) ) return; // the editor test player's flashlight
		var ownerClass = ClassOf( e.OuterIndex );
		// Room lamps hide their light in the template; setVis / lightOut_* show it while the lamp is on (docs/audit-player-lighting.md §2.1).
		if ( (Hidden( index ) && !HiddenLampClasses.Contains( ownerClass ?? "" )) || ActorHidden( e.OuterIndex ) || !InheritedValue( index, "bAffectsWorld", true ) ) return;
		if ( ActorRules.For( ownerClass ) is ActorRules.Rule.Remove or ActorRules.Rule.HideVisuals || HiddenAtBeginPlay( index, Owners( index ).Root ) ) return;
		data.Lights.Add( LightOf( index ) );
	}

	static readonly HashSet<string> HiddenLampClasses = new( StringComparer.OrdinalIgnoreCase )
	{
		"ceilingLamp_C", "ceilingLamp_hanging_C", "lightOut_ceil_C", "lightOut_floor_C", "lightOut_wall_C",
	};

	/// <summary>A light component's values, visible or not.</summary>
	WorldData.Light LightOf( int index )
	{
		var e = _pkg.Exports[index - 1];
		var type = e.ClassName switch { "SpotLightComponent" => "Spot", "RectLightComponent" => "Rect", _ => "Point" };
		// Rect lights have no legacy falloff
		var inverseSquared = type == "Rect" || InheritedValue( index, "bUseInverseSquaredFalloff", true );
		return new WorldData.Light
		{
			Type = type,
			Transform = World( index ),
			Owner = _pkg.ObjectName( e.OuterIndex ) ?? "",
			OwnerClass = ClassOf( e.OuterIndex ),
			Color = (Inherited<float[]>( index, "LightColor" ) ?? new[] { 1f, 1f, 1f, 1f }).Select( ( c, i ) => i < 3 ? SrgbToLinear( c ) : c ).ToArray(),
			Intensity = Brightness( index, type, inverseSquared ),
			Authored = InheritedValue( index, "Intensity", type == "Rect" ? 4f : 5000f ),
			InverseSquared = inverseSquared,
			FalloffExponent = InheritedValue( index, "LightFalloffExponent", 8f ),
			Radius = InheritedValue( index, "AttenuationRadius", 1000f ),
			InnerCone = InheritedValue( index, "InnerConeAngle", 0f ),
			OuterCone = InheritedValue( index, "OuterConeAngle", 44f ),
			Shadows = InheritedValue( index, "CastShadows", true ),
		};
	}

	// BillboardComponent: droneConsole's doorAx hinge and droneSellLocation's loc (the drone's pickup point).
	static readonly HashSet<string> MachinePartClasses = new() { "BoxComponent", "ArrowComponent", "AudioComponent", "PointLightComponent", "SceneComponent", "BillboardComponent" };

	/// <summary>SplineCurves.Position.Points (OutVal, ArriveTangent, LeaveTangent) moved into world space.</summary>
	void ReadDroneSpline( int index, WorldData data )
	{
		var m = World( index );
		float[] Point( float[] p ) => new[] { p[0] * m.M00 + p[1] * m.M10 + p[2] * m.M20 + m.TX, p[0] * m.M01 + p[1] * m.M11 + p[2] * m.M21 + m.TY, p[0] * m.M02 + p[1] * m.M12 + p[2] * m.M22 + m.TZ };
		float[] Vector( float[] v ) => new[] { v[0] * m.M00 + v[1] * m.M10 + v[2] * m.M20, v[0] * m.M01 + v[1] * m.M11 + v[2] * m.M21, v[0] * m.M02 + v[1] * m.M12 + v[2] * m.M22 };
		var points = Props( index ).Struct( "SplineCurves" )?.Struct( "Position" )?.Array( "Points" ) ?? new();
		data.DroneSpline.Clear();
		foreach ( var p in points.OfType<PropertyBag>() )
		{
			if ( p.Get<float[]>( "OutVal" ) is not { Length: 3 } at ) continue;
			data.DroneSpline.Add( (Point( at ), Vector( p.Get<float[]>( "ArriveTangent" ) ?? new float[3] ), Vector( p.Get<float[]>( "LeaveTangent" ) ?? new float[3] )) );
		}
	}

	/// <summary>A component of a <see cref="ActorRules.MachineClasses"/> actor (or of one of its child actors).</summary>
	void ReadMachinePart( int index, WorldData data )
	{
		var e = _pkg.Exports[index - 1];
		var (actor, root) = Owners( index );
		var rootClass = ClassOf( root );
		if ( rootClass is null || !ActorRules.MachineClasses.Contains( rootClass ) || ClassOf( root > 0 ? _pkg.Exports[root - 1].OuterIndex : 0 ) != "Level" ) return;
		var part = new WorldData.MachinePart
		{
			Root = _pkg.ObjectName( root ), RootClass = rootClass, Owner = _pkg.ObjectName( actor ), OwnerClass = ClassOf( actor ),
			Component = e.ObjectName, Class = e.ClassName, Transform = World( index ),
		};
		if ( e.ClassName == "BoxComponent" )
		{
			part.Extent = Inherited<float[]>( index, "BoxExtent" ) ?? new[] { 32f, 32f, 32f };
			part.Usable = BodyField( index, "ObjectType" ) == "ECC_GameTraceChannel2" && BodyField( index, "CollisionEnabled" )?.EndsWith( "NoCollision" ) != true;
		}
		else if ( e.ClassName == "AudioComponent" )
		{
			part.Sound = ResolvePath( index, "Sound" );
			part.Volume = InheritedValue( index, "VolumeMultiplier", 1f );
			part.Pitch = InheritedValue( index, "PitchMultiplier", 1f );
		}
		else if ( e.ClassName == "PointLightComponent" ) part.Light = LightOf( index );
		data.MachineParts.Add( part );
	}

	/// <summary>A BodyInstance field, instance first, then the component template.</summary>
	string BodyField( int index, string name )
	{
		var template = _pkg.Exports[index - 1].TemplateIndex;
		return Props( index ).Struct( "BodyInstance" )?.Get<string>( name )
			?? (template < 0 ? TemplateProps( _pkg, template, 0 )?.Struct( "BodyInstance" )?.Get<string>( name ) : null);
	}

	/// <summary>
	/// With legacy falloff Intensity already is the peak brightness; physically based lights are converted to candelas
	/// (Unreal's unitless scale is 625 per candela; lumens spread over the cone's solid angle, 4π sr for point lights).
	/// </summary>
	float Brightness( int index, string type, bool inverseSquared )
	{
		// RectLightComponent's constructor default is 4 (unitless), the other local lights' 5000
		var intensity = InheritedValue( index, "Intensity", type == "Rect" ? 4f : 5000f );
		if ( !inverseSquared ) return intensity;
		var units = InheritedValue( index, "IntensityUnits", "" );
		if ( units.EndsWith( "Candelas" ) ) return intensity;
		if ( !units.EndsWith( "Lumens" ) ) return intensity / 625f;
		// Rect lights are cosine (Lambertian) emitters: lm = π cd
		if ( type == "Rect" ) return intensity / MathF.PI;
		var cosHalf = type == "Spot" ? MathF.Cos( InheritedValue( index, "OuterConeAngle", 44f ) * MathF.PI / 180 ) : -1f;
		return intensity / (2 * MathF.PI * (1 - cosHalf));
	}

	/// <summary>LightColor is an sRGB FColor; Unreal lights in linear space.</summary>
	static float SrgbToLinear( float c ) => c <= 0.04045f ? c / 12.92f : MathF.Pow( (c + 0.055f) / 1.055f, 2.4f );

	void ReadTransition( int index, WorldData data )
	{
		var props = Props( index );
		var box = props.Get<ObjectRef>( "Box" ).Index;
		data.Transitions.Add( new WorldData.Transition
		{
			Name = _pkg.Exports[index - 1].ObjectName,
			Area = props.Get<string>( "subArea" ) ?? "",
			Box = box > 0 ? World( box ) : ActorTransform( index ),
			Extent = (box > 0 ? Inherited<float[]>( box, "BoxExtent" ) : null) ?? new[] { 32f, 32f, 32f },
		} );
	}

	/// <summary>A bind-pose skeletal mesh of an allowed owner class (see <see cref="ActorRules.SkeletalClasses"/>).</summary>
	void ReadSkeletalMesh( int index, WorldData data )
	{
		var e = _pkg.Exports[index - 1];
		var ownerClass = ClassOf( e.OuterIndex );
		if ( ownerClass is null || !ActorRules.SkeletalClasses.Contains( ownerClass ) || Hidden( index ) || ActorHidden( e.OuterIndex ) ) return;
		var mesh = ResolvePath( index, "SkeletalMesh" );
		if ( mesh is null ) return;
		var (_, root) = Owners( index );
		data.SkeletalMeshes.Add( new WorldData.Placement
		{
			Mesh = mesh, Owner = _pkg.ObjectName( e.OuterIndex ), OwnerClass = ownerClass, Component = e.ObjectName,
			Root = _pkg.ObjectName( root ), Materials = OverrideMaterials( index ), Collision = false, Transforms = { World( index ) },
		} );
	}

	/// <summary>A component reference of an actor, by property name (e.g. "sensor").</summary>
	int Component( int actor, string name ) => Props( actor ).Get<ObjectRef>( name ).Index;

	/// <summary>
	/// door.ExecuteUbergraph_door: the sensor's overlaps open it while @active; doorOpen lerps door_L_root to +@openDoor
	/// and door_R_root to -@openDoor (relative to "resize"); @autoclose closes it again (RetriggerableDelay 5 s).
	/// </summary>
	void ReadDoor( int index, WorldData data )
	{
		var e = _pkg.Exports[index - 1];
		var root = Props( index ).Get<ObjectRef>( "RootComponent" ).Index;
		var leaf = Component( index, "door_L_root" );
		var frame = leaf > 0 ? Props( leaf ).Get<ObjectRef>( "AttachParent" ).Index : 0;
		var sensor = Component( index, "sensor" );
		if ( root <= 0 || frame <= 0 ) return;
		var open = InheritedValue<float[]>( index, "openDoor", null ) ?? new[] { 70f, 0, 0 };
		var m = World( frame );
		float[] Slide( float s ) => new[] { s * (open[0] * m.M00 + open[1] * m.M10 + open[2] * m.M20), s * (open[0] * m.M01 + open[1] * m.M11 + open[2] * m.M21), s * (open[0] * m.M02 + open[1] * m.M12 + open[2] * m.M22) };
		data.Doors.Add( new WorldData.Door
		{
			Name = e.ObjectName, Class = e.ClassName,
			Key = InheritedValue( index, "key", "" ),
			Keycard = InheritedValue( index, "keycardName", "None" ),
			Active = InheritedValue( index, "active", true ),
			Autoclose = InheritedValue( index, "autoclose", true ),
			Jammed = e.ClassName == "door_pryable_C",
			Transform = World( root ),
			Sensor = sensor > 0 ? World( sensor ) : World( frame ),
			SensorExtent = (sensor > 0 ? Inherited<float[]>( sensor, "BoxExtent" ) : null) ?? new[] { 100f, 150f, 100f },
			SlideL = Slide( 1 ), SlideR = Slide( -1 ),
		} );
	}

	/// <summary>passwordLock: @password (CDO "1111") opens @door, found by its key matching @door_key.</summary>
	void ReadKeypad( int index, WorldData data )
	{
		var props = Props( index );
		data.Keypads.Add( new WorldData.Keypad
		{
			Name = _pkg.Exports[index - 1].ObjectName,
			Key = props.Get<string>( "key" ) ?? "",
			PairKey = props.Get<string>( "pair_key" ) ?? "",
			DoorKey = props.Get<string>( "door_key" ) ?? "",
			Password = InheritedValue( index, "password", "1111" ),
			Protected = InheritedValue( index, "protected", false ),
			Transform = ActorTransform( index ),
		} );
	}

	/// <summary>
	/// lightswitch.use / buttons press: runTrigger on @objects[0]. For a switch that is a trigger_lightRoot whose
	/// updLig sets every @lights and @ambs actor active; for the garage button it is garage_2.
	/// </summary>
	void ReadControl( int index, WorldData data )
	{
		var e = _pkg.Exports[index - 1];
		var control = new WorldData.Control { Name = e.ObjectName, Class = e.ClassName, Key = Props( index ).Get<string>( "key" ) ?? "", Transform = ActorTransform( index ) };
		foreach ( var target in Props( index ).Array( "objects" ).OfType<ObjectRef>().Where( o => o.Index > 0 ) )
		{
			if ( e.ClassName == "buttons_C" ) { control.Targets.Add( _pkg.ObjectName( target.Index ) ); continue; }
			var root = Props( target.Index );
			control.Targets.AddRange( root.Array( "lights" ).Concat( root.Array( "ambs" ) ).OfType<ObjectRef>().Where( o => o.Index > 0 ).Select( o => _pkg.ObjectName( o.Index ) ) );
		}
		data.Controls.Add( control );
	}

	void ReadBlueprint( int index, WorldData data )
	{
		var e = _pkg.Exports[index - 1];
		var b = new WorldData.Blueprint { Name = e.ObjectName, Class = e.ClassName, ClassPath = KismetVm.PakPath( _pkg.ImportPackagePath( e.ClassIndex ) ?? "" ), Export = index, Transform = ActorTransform( index ) };
		foreach ( var v in Props( index ).Values )
			foreach ( var r in v is List<object> l ? l.OfType<ObjectRef>() : v is ObjectRef one ? new[] { one } : Enumerable.Empty<ObjectRef>() )
				if ( r.Index > 0 && r.Index <= _pkg.Exports.Count && ClassOf( _pkg.Exports[r.Index - 1].OuterIndex ) == "Level" ) b.Refs.Add( _pkg.Exports[r.Index - 1].ObjectName );
		// Component variables: object properties naming an export this actor owns (the SCS instances the map saved)
		var parts = new Dictionary<int, WorldData.Part>();
		foreach ( var (name, v) in Props( index ) )
		{
			if ( name == "RootComponent" || v is not ObjectRef { Index: > 0 } c || c.Index > _pkg.Exports.Count || _pkg.Exports[c.Index - 1].OuterIndex != index || parts.ContainsKey( c.Index ) ) continue;
			var cls = _pkg.Exports[c.Index - 1].ClassName;
			if ( !cls.EndsWith( "Component" ) || cls is "TimelineComponent" ) continue;
			var part = parts[c.Index] = new WorldData.Part { Var = name, Class = cls, World = World( c.Index ), Relative = Inherited<float[]>( c.Index, "RelativeLocation" ) ?? new float[3],
				Rotation = Inherited<float[]>( c.Index, "RelativeRotation" ) ?? new float[3] };
			switch ( cls )
			{
				case "BoxComponent": part.Extent = Inherited<float[]>( c.Index, "BoxExtent" ) ?? new[] { 32f, 32f, 32f }; break;
				case "SphereComponent": { var r = InheritedValue( c.Index, "SphereRadius", 32f ); part.Extent = new[] { r, r, r }; break; }
				case "CapsuleComponent": { var r = InheritedValue( c.Index, "CapsuleRadius", 22f ); part.Extent = new[] { r, r, InheritedValue( c.Index, "CapsuleHalfHeight", 44f ) }; break; }
				case "AudioComponent":
					(part.Sound, part.Volume, part.Pitch) = (ResolvePath( c.Index, "Sound" ), InheritedValue( c.Index, "VolumeMultiplier", 1f ), InheritedValue( c.Index, "PitchMultiplier", 1f ));
					break;
			}
			if ( part.Extent != null ) part.Blocks = BlocksPlayers( c.Index, "OverlapAllDynamic" ); // UShapeComponent's default profile
		}
		foreach ( var (i, part) in parts )
			part.Parent = parts.GetValueOrDefault( Props( i ).Get<ObjectRef>( "AttachParent" ).Index )?.Var;
		b.Parts.AddRange( parts.Values );
		data.Blueprints.Add( b );
	}

	/// <summary>garage.set: Box extent (400,10,lerp(175,0,a)) at z 350-halfZ, i.e. it shrinks into the top as a goes 0..1.</summary>
	void ReadGarage( int index, WorldData data )
	{
		var box = Component( index, "Box" );
		if ( box <= 0 ) return;
		data.Garages.Add( new WorldData.Garage
		{
			Name = _pkg.Exports[index - 1].ObjectName,
			Key = InheritedValue( index, "key", "garageDoor" ),
			Box = World( box ),
			Extent = Inherited<float[]>( box, "BoxExtent" ) ?? new[] { 400f, 10f, 175f },
		} );
	}

	/// <summary>Note pages (text: string[], text_u: FText[]), loot row and propData.canCollect of a placed prop actor.</summary>
	void ReadProp( int index, WorldData data )
	{
		var e = _pkg.Exports[index - 1];
		var props = Props( index );
		var prop = new WorldData.Prop { Name = e.ObjectName, Class = e.ClassName };
		var pages = props.Array( "text" ).OfType<string>().ToList();
		if ( pages.Count == 0 ) pages = TextArray( index, "text_u" );
		pages = pages.Where( p => !string.IsNullOrWhiteSpace( p ) ).ToList();
		if ( pages.Count > 0 ) prop.Text = string.Join( "\n\n", pages );
		// spawnLoot is what the placed container rolls; lootEntry (a DataTableRowHandle, CDO-inherited, e.g. prop_container_sbox_C's "sbox") backs it
		prop.Loot = InheritedValue( index, "spawnLoot", "None" ) is var loot && loot != "None" ? loot : LootEntry( index );
		if ( props.Struct( "propData" ) is { } propData )
			foreach ( var (k, v) in propData )
				if ( k.StartsWith( "canCollect_" ) && v is bool collect ) prop.CanCollect = collect;
		prop.PropId = InheritedValue( index, "name", "" ) is { Length: > 0 } id && id != "None" ? id : null;
		if ( InheritedValue( index, "customShadows", false ) )
			prop.ShadowOverride = InheritedValue( index, "doCastShadow", false );
		prop.Locked = InheritedValue( index, "locked", false );
		prop.Static = InheritedValue( index, "static", false );
		prop.Frozen = InheritedValue( index, "frozen", false ) || InheritedValue( index, "doStick", false );
		prop.DirtLevel = InheritedValue( index, "dirtLevel", (byte)0 );
		if ( e.ClassName is "prop_safe_C" or "prop_safe_maid_C" )
		{
			prop.Password = InheritedValue( index, "password", "" );
			prop.Objects = InheritedValue<List<object>>( index, "objects", null )?.OfType<string>().ToList() ?? new();
		}
		// prop_microwaveDoor_C and prop_safeDoor_C are prop_swinger_Cs too (their CDOs set swingLimitAngle 60)
		if ( e.ClassName.StartsWith( "prop_swinger", StringComparison.OrdinalIgnoreCase ) || e.ClassName is "prop_microwaveDoor_C" or "prop_safeDoor_C" )
		{
			prop.HingeAxis = InheritedValue( index, "axis", "ERigControlAxis::Z" )[^1..];
			prop.HingeLocation = InheritedValue<float[]>( index, "axisLocation", null ) ?? new float[3];
			// Fallbacks are Default__prop_swinger_C's
			prop.HingeLimit = InheritedValue( index, "swingLimitAngle", 45f );
			prop.HingeOffset = InheritedValue( index, "swingOffset", 0f );
			prop.HingeRotateAxis = InheritedValue( index, "rotateAxis", 90f );
			prop.HingeForce = InheritedValue( index, "force", -100f );
			prop.HingeOpened = InheritedValue( index, "opened", false );
			prop.HingeBackwards = InheritedValue( index, "isBackwards", false );
			prop.HingeVertical = InheritedValue( index, "isVertical", false );
			prop.HingeLockable = InheritedValue( index, "isLockable", false );
			if ( InheritedValue( index, "hasSound", true ) )
				for ( var i = 1; i <= _pkg.Exports.Count; i++ )
					if ( _pkg.Exports[i - 1].OuterIndex == index && _pkg.Exports[i - 1].ObjectName is "audio_open" or "audio_close" )
					{
						var sound = ResolvePath( i, "Sound" );
						if ( _pkg.Exports[i - 1].ObjectName == "audio_open" ) prop.HingeOpenSound = sound; else prop.HingeCloseSound = sound;
					}
		}
		if ( prop.Loot is not null ) prop.Items = RollLoot( prop.Loot, e.ObjectName );
		data.Props[prop.Name] = prop;
		if ( InstaBreak( index ) ) data.Broken.Add( (e.ObjectName, ActorTransform( index )) );
	}

	/// <summary>lootEntry.RowName from the instance, else from its class defaults; null for None.</summary>
	string LootEntry( int index )
	{
		var own = Props( index ).Struct( "lootEntry" )?.Get<string>( "RowName" );
		if ( own is null || own == "None" )
		{
			var template = _pkg.Exports[index - 1].TemplateIndex;
			own = (template < 0 ? TemplateProps( _pkg, template, 0 ) : null)?.Struct( "lootEntry" )?.Get<string>( "RowName" );
		}
		return own is null || own == "None" ? null : own;
	}

	/// <summary>
	/// A TextRenderComponent that shows text in game. sign_C's construction script ("gen") bakes each blade's text,
	/// visibility, flip scale and alignment into the instance, so hidden blades come out as bVisible=false or empty text.
	/// </summary>
	void ReadTextRender( int index, WorldData data )
	{
		var e = _pkg.Exports[index - 1];
		if ( Hidden( index ) || ActorHidden( e.OuterIndex ) ) return;
		var ownerClass = ClassOf( e.OuterIndex );
		if ( ActorRules.For( ownerClass ) is ActorRules.Rule.Remove or ActorRules.Rule.HideVisuals || HiddenAtBeginPlay( index, Owners( index ).Root ) ) return;
		// UTextRenderComponent's constructor default text is "Text": an unedited helper label
		var text = InheritedText( index, "Text" ) ?? "Text";
		if ( string.IsNullOrWhiteSpace( text ) || text == "Text" ) return;
		static int Align( string v, int fallback ) => v switch
		{
			null => fallback,
			_ when v.EndsWith( "_Left" ) || v.EndsWith( "TextTop" ) || v.EndsWith( "QuadTop" ) => 0,
			_ when v.EndsWith( "_Center" ) || v.EndsWith( "TextCenter" ) => 1,
			_ => 2,
		};
		data.Texts.Add( new WorldData.TextSign
		{
			Owner = _pkg.ObjectName( e.OuterIndex ),
			OwnerClass = ownerClass,
			Component = e.ObjectName,
			Text = text,
			Transform = World( index ),
			WorldSize = InheritedValue( index, "WorldSize", 26f ),
			Color = Inherited<float[]>( index, "TextRenderColor" ) ?? new[] { 1f, 1f, 1f, 1f },
			HAlign = Align( InheritedValue<string>( index, "HorizontalAlignment", null ), 0 ),
			VAlign = Align( InheritedValue<string>( index, "VerticalAlignment", null ), 2 ),
			XScale = InheritedValue( index, "XScale", 1f ),
			YScale = InheritedValue( index, "YScale", 1f ),
		} );
	}

	readonly Dictionary<int, string> _dishNames = new();

	/// <summary>
	/// sign_C.upd: a text "\s N" shows gamemode.dishs[N-1].nameDish at runtime (dish_C @index order), e.g. "\s 12" is "Mike".
	/// </summary>
	void ResolveDishNames( WorldData data )
	{
		foreach ( var t in data.Texts )
			if ( t.Text.StartsWith( "\\s", StringComparison.Ordinal ) && int.TryParse( t.Text[2..].Trim(), out var n ) )
				t.Text = _dishNames.TryGetValue( n - 1, out var name ) && !string.IsNullOrEmpty( name ) ? name : $"Dish {n}";
	}

	/// <summary>sitBox_C: where its chair (the root actor of the ChildActorComponent that spawned it) seats the player.</summary>
	void ReadSeat( int index, WorldData data )
	{
		var root = Props( index ).Get<ObjectRef>( "RootComponent" ).Index;
		var level = root > 0 ? Owners( root ).Root : index;
		data.Seats.Add( new WorldData.Seat
		{
			Name = _pkg.Exports[index - 1].ObjectName,
			Root = _pkg.ObjectName( level ),
			RootClass = ClassOf( level ),
			Transform = ActorTransform( index ),
			Location = InheritedValue<float[]>( index, "location", null ) ?? new[] { 0f, 0f, 60f },
		} );
	}

	/// <summary>dirthole_item_C: @name is the list_props id buried there (g_bone_*, reginald), None for an empty hole.</summary>
	void ReadDigSpot( int index, WorldData data )
	{
		var e = _pkg.Exports[index - 1];
		if ( ClassOf( e.OuterIndex ) != "Level" ) return;
		data.DigSpots.Add( new WorldData.DigSpot
		{
			Name = e.ObjectName,
			Class = e.ClassName,
			Item = e.ClassName == "dirthole_rake_C" ? null : InheritedValue( index, "name", "None" ) is var item && item != "None" ? item : null,
			Transform = ActorTransform( index ),
		} );
	}

	/// <summary>indoorAmbienceVolume_C: Box extent, @room, @sound (SoundWave/Cue path), @audio_volume, @audio_pitch/Audio.PitchMultiplier, priority and @reverb.</summary>
	void ReadAmbience( int index, WorldData data )
	{
		var box = Component( index, "Box" );
		if ( box <= 0 ) return;
		var audio = Component( index, "Audio" );
		var props = Props( index );
		string Path( string name ) => props.Get<ObjectRef>( name ) is { Index: < 0 } o ? _pkg.ImportPackagePath( o.Index ) : null;
		float Num( int idx, string key, float fallback )
		{
			if ( Props( idx ).TryGetValue( key, out var own ) && own is IConvertible c ) return Convert.ToSingle( c );
			var template = _pkg.Exports[idx - 1].TemplateIndex;
			var inherited = template < 0 ? TemplateProps( _pkg, template, 0 ) : null;
			return inherited is not null && inherited.TryGetValue( key, out var val ) && val is IConvertible ic ? Convert.ToSingle( ic ) : fallback;
		}
		var actorPitch = Num( index, "audio_pitch", 1f );
		var compPitch = audio > 0 ? Num( audio, "PitchMultiplier", 1f ) : 1f;
		data.AmbienceZones.Add( new WorldData.AmbienceZone
		{
			Name = _pkg.Exports[index - 1].ObjectName,
			Room = InheritedValue( index, "room", "" ),
			Sound = Path( "sound" ),
			Reverb = props.Get<ObjectRef>( "reverb" ) is { Index: < 0 } reverb ? _pkg.ObjectName( reverb.Index ) : null,
			Volume = Num( index, "audio_volume", 1f ),
			Pitch = (actorPitch > 0 ? actorPitch : 1f) * (compPitch > 0 ? compPitch : 1f),
			Priority = Num( index, "priority", 1f ),
			VolumePriority = Num( index, "volume_priority", 0f ),
			Box = World( box ),
			Extent = Inherited<float[]>( box, "BoxExtent" ) ?? new[] { 32f, 32f, 32f },
		} );
	}

	/// <summary>A TextProperty from the export, else from its archetype chain; null when none sets it.</summary>
	string InheritedText( int index, string name )
	{
		if ( TextOf( _pkg, index, name ) is { } own ) return own;
		var (pkg, template) = (_pkg, _pkg.Exports[index - 1].TemplateIndex);
		for ( var depth = 0; template < 0 && depth < 6; depth++ )
		{
			if ( !TryResolveTemplate( pkg, template, out var tpkg, out var texport ) ) return null;
			if ( TextOf( tpkg, texport, name ) is { } inherited ) return inherited;
			(pkg, template) = (tpkg, tpkg.Exports[texport - 1].TemplateIndex);
		}
		return null;
	}

	static string TextOf( UnrealPackage pkg, int index, string name )
	{
		try { return VotvCatalog.TextFields( pkg, pkg.ExportReader( pkg.Exports[index - 1] ) ).GetValueOrDefault( name ); }
		catch ( Exception ) { return null; }
	}

	/// <summary>
	/// ExecuteUbergraph_prop_cubicle @15..80: with @instaBreak, BeginPlay waits a tick and calls addDamage(999999), so the
	/// actor breaks before anyone sees it (prop_cubicle6_11, placed 2.7 m up so its desk and clutter tumble to the floor).
	/// </summary>
	bool InstaBreak( int actor ) => actor > 0 && Props( actor ).Get( "instaBreak", false );

	static int ChipType( string value ) =>
		value is not null && value.LastIndexOf( "NewEnumerator", StringComparison.Ordinal ) is var at && at >= 0
		&& int.TryParse( value[(at + "NewEnumerator".Length)..], out var n ) ? n : 0;

	/// <summary>
	/// garbagePileSpawner_C.prepareSpawn (construction script) bakes each pile into @spawnTrashAt / @spawnTypes, which
	/// BeginPlay spawns as actorChipPile_C. Each pile's init then scales its mound by 1.2..1.3 across and 1..1.1 up; the
	/// middle of those ranges stands in for the roll.
	/// </summary>
	void ReadPileSpawner( int index, WorldData data )
	{
		var props = Props( index );
		var at = props.Array( "spawnTrashAt" ).OfType<PropertyBag>().ToList();
		var types = props.Array( "spawnTypes" ).OfType<string>().ToList();
		var name = _pkg.Exports[index - 1].ObjectName;
		for ( var i = 0; i < at.Count; i++ )
		{
			var t = at[i];
			var scale = t.Get<float[]>( "Scale3D" ) ?? new[] { 1f, 1f, 1f };
			data.GarbagePiles.Add( new WorldData.GarbagePile
			{
				Owner = name,
				FromSpawner = true,
				Type = ChipType( i < types.Count ? types[i] : null ),
				Transform = UMatrix.FromQuat( t.Get<float[]>( "Rotation" ) ?? new[] { 0f, 0f, 0f, 1f }, t.Get<float[]>( "Translation" ) ?? new float[3],
					new[] { scale[0] * 1.25f, scale[1] * 1.25f, scale[2] * 1.05f } ),
			} );
		}
	}

	/// <summary>A pile placed in the level: its StaticMesh component already holds init's random yaw and scale.</summary>
	void ReadChipPile( int index, WorldData data )
	{
		var props = Props( index );
		var mesh = props.Get<ObjectRef>( "StaticMesh" ).Index;
		data.GarbagePiles.Add( new WorldData.GarbagePile
		{
			Owner = _pkg.Exports[index - 1].ObjectName,
			Type = ChipType( props.Get<string>( "chipType" ) ),
			Transform = mesh > 0 ? World( mesh ) : ActorTransform( index ),
		} );
	}

	/// <summary>
	/// enum_trashType's stored value: NewEnumerator8 ("empty") is 0 and NewEnumerator0..7 (plastic..organic) are 1..8, the
	/// order trashBitsPile.trashToProp switches on.
	/// </summary>
	static int TrashType( string value ) => ChipType( value ) is var n && value is not null && value.Contains( "NewEnumerator" ) ? (n == 8 ? 0 : n + 1) : 0;

	/// <summary>A trashBitsPile_C junk heap: its picked mesh, the two trash types (CDO typeA plastic, typeB empty) and any stored amounts.</summary>
	void ReadTrashBits( int index, WorldData data )
	{
		var props = Props( index );
		var mesh = props.Get<ObjectRef>( "StaticMesh" ).Index;
		var path = mesh > 0 ? ResolvePath( mesh, "StaticMesh" ) : null;
		if ( path is null ) return;
		var name = _pkg.Exports[index - 1].ObjectName;
		data.TrashBits.Add( new WorldData.TrashBitsPile
		{
			Owner = name,
			Mesh = path,
			Transform = World( mesh ),
			TypeA = TrashType( InheritedValue( index, "typeA", "enum_trashType::NewEnumerator0" ) ),
			TypeB = TrashType( InheritedValue<string>( index, "typeB", null ) ),
			Shape = InheritedValue( index, "shape", 0 ),
			AmountA = InheritedValue( index, "amountA", 0 ),
			AmountB = InheritedValue( index, "amountB", 0 ),
			Key = props.Get<string>( "key" ) ?? name,
		} );
	}

	/// <summary>trasher_C: BeginPlay scatters @amount trash props within ±50 cm at RandomUnitVector·@force.</summary>
	void ReadTrasher( int index, WorldData data )
	{
		var spawn = new HashSet<string>( StringComparer.OrdinalIgnoreCase );
		foreach ( var kind in new[] { "paper", "plastic", "wood", "rubber", "glass", "elec", "metal", "bags", "oraganics", "cardboard", "smallPaper" } )
			if ( InheritedValue( index, "spawn_" + kind, true ) ) spawn.Add( kind );
		data.Trashers.Add( new WorldData.Trasher
		{
			Owner = _pkg.Exports[index - 1].ObjectName, Transform = ActorTransform( index ),
			Amount = InheritedValue( index, "amount", 10 ), Force = InheritedValue( index, "force", 500f ), Spawn = spawn,
		} );
	}

	/// <summary>One roll of a list_lootTable row, seeded by the actor name so every client gets the same contents.</summary>
	List<string> RollLoot( string row, string seed ) => VotvCatalog.For( _pak ).Roll( row, seed );

	/// <summary>Rows of a cooked UDataTable: tagged properties, then a count of (row name, tagged row struct).</summary>
	public static List<(string Name, PropertyBag Row)> DataTableRows( UnrealPackage pkg )
	{
		var r = pkg.ExportReader( pkg.FindExport( "DataTable" ) ?? throw new InvalidDataException( $"{pkg.Path}: no DataTable" ) );
		PropertyReader.ReadTagged( pkg, r );
		PropertyReader.SkipObjectGuid( r );
		var rows = new List<(string, PropertyBag)>();
		for ( var count = r.I32(); count > 0 && rows.Count < count; ) rows.Add( (pkg.Name( r ), PropertyReader.ReadTagged( pkg, r )) );
		return rows;
	}

	/// <summary>
	/// An ArrayProperty of FText on the export itself (PropertyReader leaves text unread): each element's source string
	/// for Base history (namespace, key, source) or the culture-invariant string of None history.
	/// </summary>
	List<string> TextArray( int index, string property )
	{
		var result = new List<string>();
		var r = _pkg.ExportReader( _pkg.Exports[index - 1] );
		try
		{
			while ( true )
			{
				var name = _pkg.Name( r );
				if ( name == "None" ) return result;
				var type = _pkg.Name( r );
				var size = r.I32();
				r.I32(); // array index
				string inner = null;
				switch ( type )
				{
					case "StructProperty": _pkg.Name( r ); r.Skip( 16 ); break;
					case "BoolProperty": r.U8(); break;
					case "ByteProperty": case "EnumProperty": _pkg.Name( r ); break;
					case "ArrayProperty": case "SetProperty": inner = _pkg.Name( r ); break;
					case "MapProperty": _pkg.Name( r ); _pkg.Name( r ); break;
				}
				if ( r.U8() != 0 ) r.Skip( 16 );
				var start = r.Position;
				if ( name == property && type == "ArrayProperty" && inner == "TextProperty" )
				{
					for ( var count = r.I32(); count > 0 && result.Count < count; )
					{
						r.U32(); // flags
						var history = (sbyte)r.U8();
						if ( history == 0 ) { r.FString(); r.FString(); result.Add( r.FString() ?? "" ); }
						else if ( history == -1 ) result.Add( r.I32() != 0 ? r.FString() ?? "" : "" );
						else break; // other histories (string tables, formats) aren't note text
					}
					return result;
				}
				r.Position = start + (type == "BoolProperty" ? 0 : size);
			}
		}
		catch ( Exception ) { return result; }
	}

	/// <summary>World transform of any scene component export (for inspection tools).</summary>
	public UMatrix WorldTransform( int exportIndex ) => World( exportIndex );

	/// <summary>
	/// Pass 4A world controls as <see cref="WorldData.Actors"/> markers: each generator_C's button_activate box (named by the
	/// generator's key, "generator1".."3"), each serverBox_C rack (named by its "name", e.g. "a4-2") and each driveSlot_C's
	/// drivePort box (named by its owner, e.g. "driveSlot_comp_GEN_VARIABLE_...").
	/// </summary>
	void ReadWorldControl( int index, WorldData data )
	{
		var e = _pkg.Exports[index - 1];
		if ( e.ClassName == "serverBox_C" && ClassOf( e.OuterIndex ) == "Level" )
			data.Actors.Add( (e.ClassName, Props( index ).Get<string>( "name" ) ?? e.ObjectName, ActorTransform( index )) );
		else if ( e.ClassName == "BoxComponent" && e.ObjectName == "button_activate" && ClassOf( e.OuterIndex ) == "generator_C" )
			data.Actors.Add( ("generator_C", Props( e.OuterIndex ).Get<string>( "key" ) ?? _pkg.ObjectName( e.OuterIndex ), World( index )) );
		else if ( e.ClassName == "BoxComponent" && e.ObjectName == "drivePort" && ClassOf( e.OuterIndex ) == "driveSlot_C" )
			data.Actors.Add( ("driveSlot_C", _pkg.ObjectName( e.OuterIndex ), World( index )) );
	}

	UMatrix ActorTransform( int actorIndex )
	{
		var root = Props( actorIndex ).Get<ObjectRef>( "RootComponent" );
		return root.Index > 0 ? World( root.Index ) : UMatrix.Identity;
	}

	/// <summary>World transform of a scene component: its relative transform, then its attach parent's world transform.</summary>
	UMatrix World( int index ) => WorldFrame( index, 0 ).Matrix;

	/// <summary>An FTransform kept decomposed: R holds the unit rotation axes and the translation, S the scale.</summary>
	struct Frame
	{
		public UMatrix R;
		public float SX, SY, SZ;

		public readonly UMatrix Matrix => R with
		{
			M00 = R.M00 * SX, M01 = R.M01 * SX, M02 = R.M02 * SX,
			M10 = R.M10 * SY, M11 = R.M11 * SY, M12 = R.M12 * SY,
			M20 = R.M20 * SZ, M21 = R.M21 * SZ, M22 = R.M22 * SZ,
		};
	}

	static readonly float[] UnitScale = { 1f, 1f, 1f };
	readonly Dictionary<string, Dictionary<string, Frame>> _meshSockets = new( StringComparer.OrdinalIgnoreCase );

	bool TrySocket( int parent, string name, out Frame socket )
	{
		socket = default;
		var mesh = ResolvePath( parent, "SkeletalMesh" );
		if ( mesh is null || PakPath( mesh ) is not { } path ) return false;
		if ( !_meshSockets.TryGetValue( path, out var sockets ) )
		{
			_meshSockets[path] = sockets = new( StringComparer.OrdinalIgnoreCase );
			if ( !_pak.Exists( path + ".uasset" ) ) return false;
			var pkg = new UnrealPackage( _pak, path );
			var props = PropertyReader.ReadTagged( pkg, pkg.ExportReader( pkg.FindExport( "SkeletalMesh" ) ) );
			var skeleton = pkg.ImportPackagePath( props.Get<ObjectRef>( "Skeleton" ).Index );
			if ( skeleton is null || PakPath( skeleton ) is not { } asset || !_pak.Exists( asset + ".uasset" ) ) return false;
			var bones = new UnrealPackage( _pak, asset );
			var r = bones.ExportReader( bones.FindExport( "Skeleton" ) );
			PropertyReader.ReadTagged( bones, r );
			PropertyReader.SkipObjectGuid( r );
			var count = r.I32();
			if ( count <= 0 || count > (r.Length - r.Position) / 52 ) return false;
			var hierarchy = new (string Name, int Parent)[count];
			for ( var i = 0; i < count; i++ ) hierarchy[i] = (bones.Name( r ), r.I32());
			if ( r.I32() != count ) return false;
			for ( var i = 0; i < count; i++ )
			{
				float x = r.F32(), y = r.F32(), z = r.F32(), w = r.F32();
				var rotation = new UMatrix {
					M00 = 1-2*(y*y+z*z), M01 = 2*(x*y+w*z), M02 = 2*(x*z-w*y),
					M10 = 2*(x*y-w*z), M11 = 1-2*(x*x+z*z), M12 = 2*(y*z+w*x),
					M20 = 2*(x*z+w*y), M21 = 2*(y*z-w*x), M22 = 1-2*(x*x+y*y),
					TX = r.F32(), TY = r.F32(), TZ = r.F32()
				};
				var local = new Frame { R = rotation, SX = r.F32(), SY = r.F32(), SZ = r.F32() };
				var (bone, ancestor) = hierarchy[i];
				if ( ancestor >= i || ancestor < -1 ) return false;
				sockets[bone] = ancestor == -1 ? local : Compose( local, sockets[hierarchy[ancestor].Name] );
			}
		}
		return sockets.TryGetValue( name, out socket );
	}

	Frame WorldFrame( int index, int depth )
	{
		if ( _world.TryGetValue( index, out var cached ) ) return cached;
		var location = Inherited<float[]>( index, "RelativeLocation" ) ?? new float[3];
		var scale = Inherited<float[]>( index, "RelativeScale3D" ) ?? UnitScale;
		var local = new Frame { R = UMatrix.FromTRS( location, Inherited<float[]>( index, "RelativeRotation" ) ?? new float[3], UnitScale ), SX = scale[0], SY = scale[1], SZ = scale[2] };

		var parent = Props( index ).Get<ObjectRef>( "AttachParent" ).Index;
		var world = local;
		if ( parent > 0 && parent != index && depth < 32 )
		{
			var attachment = WorldFrame( parent, depth + 1 );
			var socketName = InheritedValue( index, "AttachSocketName", "None" );
			if ( socketName != "None" )
			{
				if ( TrySocket( parent, socketName, out var socket ) ) attachment = Compose( socket, attachment );
				else if ( Warnings.Count < 50 ) Warnings.Add( $"Unresolved attachment {socketName} on {_pkg.ObjectName( parent )}" );
			}
			world = Compose( local, attachment );
			if ( InheritedValue( index, "bAbsoluteLocation", false ) ) { world.R.TX = location[0]; world.R.TY = location[1]; world.R.TZ = location[2]; }
			if ( InheritedValue( index, "bAbsoluteRotation", false ) ) world.R = local.R with { TX = world.R.TX, TY = world.R.TY, TZ = world.R.TZ };
			// UBillboardComponent's C++ constructor sets absolute scale, so cooked data only records it when turned off
			var absoluteScaleDefault = _pkg.Exports[index - 1].ClassName == "BillboardComponent";
			if ( InheritedValue( index, "bAbsoluteScale", absoluteScaleDefault ) ) { world.SX = local.SX; world.SY = local.SY; world.SZ = local.SZ; }
		}
		_world[index] = world;
		return world;
	}

	/// <summary>Unreal's FTransform child * parent: rotation and scale compose apart, so a non-uniform parent scale doesn't shear children.</summary>
	static Frame Compose( in Frame c, in Frame p )
	{
		var result = new Frame { SX = c.SX * p.SX, SY = c.SY * p.SY, SZ = c.SZ * p.SZ };
		if ( c.SX < 0 || c.SY < 0 || c.SZ < 0 || p.SX < 0 || p.SY < 0 || p.SZ < 0 )
		{
			// As Unreal does with negative scale: multiply matrices, keep the product's axes (signed by the scale) and origin
			var m = c.Matrix.Then( p.Matrix );
			static float Unit( float x, float y, float z, float s ) => MathF.Sign( s ) / MathF.Max( MathF.Sqrt( x * x + y * y + z * z ), 1e-8f );
			float a = Unit( m.M00, m.M01, m.M02, result.SX ), b = Unit( m.M10, m.M11, m.M12, result.SY ), d = Unit( m.M20, m.M21, m.M22, result.SZ );
			result.R = m with
			{
				M00 = m.M00 * a, M01 = m.M01 * a, M02 = m.M02 * a,
				M10 = m.M10 * b, M11 = m.M11 * b, M12 = m.M12 * b,
				M20 = m.M20 * d, M21 = m.M21 * d, M22 = m.M22 * d,
			};
			return result;
		}
		// T = Tp + Rp( Sp * Tc )
		result.R = (c.R with { TX = c.R.TX * p.SX, TY = c.R.TY * p.SY, TZ = c.R.TZ * p.SZ }).Then( p.R );
		return result;
	}

	PropertyBag Props( int index )
	{
		if ( !_props.TryGetValue( index, out var bag ) )
			_props[index] = bag = PropertyReader.ReadTagged( _pkg, _pkg.ExportReader( _pkg.Exports[index - 1] ) );
		return bag;
	}

	/// <summary>
	/// Whether the component should be solid for players. Collision lives in BodyInstance (profile name and
	/// CollisionEnabled), on the instance or its template; with neither set, static meshes default to BlockAll.
	/// </summary>
	bool BlocksPlayers( int index, string defaultProfile = "BlockAll" )
	{
		// Instances save only the BodyInstance fields they change, so look each field up instance-first
		var own = Props( index ).Struct( "BodyInstance" );
		var template = _pkg.Exports[index - 1].TemplateIndex;
		var inherited = template < 0 ? TemplateProps( _pkg, template, 0 )?.Struct( "BodyInstance" ) : null;
		string Field( string name ) => own?.Get<string>( name ) ?? inherited?.Get<string>( name );

		var enabled = Field( "CollisionEnabled" ) ?? "";
		if ( enabled.EndsWith( "NoCollision" ) || enabled.EndsWith( "QueryOnly" ) ) return false;

		var profile = Field( "CollisionProfileName" ) ?? defaultProfile;
		if ( profile == "Custom" )
		{
			// Custom responses list only the channels that differ from Block
			var responses = (own?.Struct( "CollisionResponses" ) ?? inherited?.Struct( "CollisionResponses" ))?.Array( "ResponseArray" );
			var pawn = responses?.OfType<PropertyBag>().FirstOrDefault( r => r.Get<string>( "Channel" ) == "Pawn" )?.Get<string>( "Response" ) ?? "";
			return !pawn.EndsWith( "Ignore" ) && !pawn.EndsWith( "Overlap" );
		}
		return profile is "BlockAll" or "BlockAllDynamic" or "Default" or "InvisibleWall" or "InvisibleWallDynamic" or "PhysicsActor" or "Destructible" or "Vehicle"
			|| profile.StartsWith( "Block" );
	}

	/// <summary>A value-typed property from the export, else from its archetype chain.</summary>
	T InheritedValue<T>( int index, string name, T fallback )
	{
		if ( Props( index ).TryGetValue( name, out var own ) && own is T value ) return value;
		var template = _pkg.Exports[index - 1].TemplateIndex;
		var props = template < 0 ? TemplateProps( _pkg, template, 0 ) : null;
		return props is not null && props.TryGetValue( name, out var inherited ) && inherited is T t ? t : fallback;
	}

	/// <summary>A property from the export, else from its archetype chain (Blueprint component templates).</summary>
	T Inherited<T>( int index, string name ) where T : class
	{
		var own = Props( index ).Get<T>( name );
		if ( own is not null ) return own;
		var template = _pkg.Exports[index - 1].TemplateIndex;
		return template < 0 ? TemplateProps( _pkg, template, 0 )?.Get<T>( name ) : null;
	}

	/// <summary>Object path of a property that may be inherited, resolved in whichever package declares it.</summary>
	string ResolvePath( int index, string name )
	{
		static string Path( UnrealPackage pkg, object value ) => value is ObjectRef o && o.Index < 0 ? pkg.ImportPackagePath( o.Index ) : null;
		// A saved None overrides the template
		if ( Props( index ).TryGetValue( name, out var own ) ) return Path( _pkg, own );
		var template = _pkg.Exports[index - 1].TemplateIndex;
		return template < 0 ? TemplateValue( _pkg, template, name, 0, Path ) : null;
	}

	string ObjectPath( int index ) => index < 0 ? _pkg.ImportPackagePath( index ) : null;

	/// <summary>The nearest value of a property along an archetype chain, resolved in the package that sets it.</summary>
	T TemplateValue<T>( UnrealPackage pkg, int importIndex, string name, int depth, Func<UnrealPackage, object, T> resolve ) where T : class
	{
		if ( depth > 6 || !TryResolveTemplate( pkg, importIndex, out var tpkg, out var texport ) ) return null;
		if ( TemplatePropsOf( tpkg, texport ).TryGetValue( name, out var value ) ) return resolve( tpkg, value );
		var next = tpkg.Exports[texport - 1].TemplateIndex;
		return next < 0 ? TemplateValue( tpkg, next, name, depth + 1, resolve ) : null;
	}

	PropertyBag TemplateProps( UnrealPackage pkg, int importIndex, int depth )
	{
		if ( depth > 6 || !TryResolveTemplate( pkg, importIndex, out var tpkg, out var texport ) ) return null;
		var props = TemplatePropsOf( tpkg, texport );
		var next = tpkg.Exports[texport - 1].TemplateIndex;
		if ( next >= 0 ) return props;
		// Merge in the parent template's values for anything this one doesn't override
		var parent = TemplateProps( tpkg, next, depth + 1 );
		if ( parent is null ) return props;
		var merged = new PropertyBag();
		foreach ( var (k, v) in parent ) merged[k] = v;
		foreach ( var (k, v) in props ) merged[k] = v;
		return merged;
	}

	PropertyBag TemplatePropsOf( UnrealPackage pkg, int exportIndex )
	{
		var key = pkg.Path + "#" + exportIndex;
		if ( !_templateProps.TryGetValue( key, out var bag ) )
			_templateProps[key] = bag = PropertyReader.ReadTagged( pkg, pkg.ExportReader( pkg.Exports[exportIndex - 1] ) );
		return bag;
	}

	/// <summary>Finds the export an import refers to, by matching its name and outer's name in the import's package.</summary>
	bool TryResolveTemplate( UnrealPackage pkg, int importIndex, out UnrealPackage target, out int exportIndex )
	{
		target = null; exportIndex = 0;
		var imp = pkg.Imports[-importIndex - 1];
		var packagePath = pkg.ImportPackagePath( importIndex );
		var pakPath = packagePath is null ? null : PakPath( packagePath );
		if ( pakPath is null ) return false;

		if ( !_templatePackages.TryGetValue( pakPath, out target ) )
		{
			target = _pak.Exists( pakPath + ".uasset" ) ? new UnrealPackage( _pak, pakPath ) : null;
			_templatePackages[pakPath] = target;
		}
		if ( target is null ) return false;

		var outerName = imp.OuterIndex < 0 ? pkg.Imports[-imp.OuterIndex - 1].ObjectName : null;
		for ( var i = 0; i < target.Exports.Count; i++ )
		{
			var e = target.Exports[i];
			if ( !string.Equals( e.ObjectName, imp.ObjectName, StringComparison.OrdinalIgnoreCase ) ) continue;
			if ( outerName is not null && !string.Equals( target.ObjectName( e.OuterIndex ) ?? target.Path, outerName, StringComparison.OrdinalIgnoreCase )
				&& e.OuterIndex != 0 ) continue;
			exportIndex = i + 1;
			return true;
		}
		return false;
	}

	static string PakPath( string objectPath )
	{
		if ( objectPath.StartsWith( "/Game/", StringComparison.OrdinalIgnoreCase ) ) return "VotV/Content/" + objectPath[6..];
		if ( objectPath.StartsWith( "/Engine/", StringComparison.OrdinalIgnoreCase ) ) return "Engine/Content/" + objectPath[8..];
		return null;
	}
}



