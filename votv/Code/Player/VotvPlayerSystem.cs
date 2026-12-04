using System;
using Sandbox.UI;
using Sandbox.UI.Construct;

namespace Votv;

#if VOTV_TRUSTED
public sealed partial class VotvPlayerSystem : Sandbox.Internal.IUpdateSubscriber, Sandbox.Internal.IFixedUpdateSubscriber { }
#endif

/// <summary>
/// The local VotV player layer. One per scene, never proxied logic: every machine runs it for its own player.
/// P swaps between the untouched Sandbox controller (default) and the VotV controller. The paper and container
/// windows are registered in both modes.
/// </summary>
[Title( "VotV Player System" ), Category( "Voices of the Void" ), Icon( "person" )]
public sealed partial class VotvPlayerSystem : Component, ICameraModifier
{
	internal VotvMovement Movement { get; private set; }
	internal VotvInventory Inventory { get; private set; }
	internal VotvInteract Interact { get; private set; }
	internal VotvTools Tools { get; private set; }
	internal VotvRagdoll Ragdoll { get; private set; }
	internal VotvSurvival Survival { get; private set; }
	internal VotvEffects Effects { get; private set; }
	internal VotvDream Dream { get; private set; }
	internal VotvEquipment Equipment { get; private set; }
	internal VotvFishing Fishing { get; private set; }
	VotvHotbarUi hotbar;

	/// <summary>Zoomed onto a monitor, which then has the keyboard and the screen.</summary>
	bool ComputerFocused => Scene.GetAllComponents<VotvComputer>().Any( c => c.Focused );

	public bool IsVotvMode { get; private set; }
	internal PlayerController Player { get; private set; }
	internal Guid RestoredPeerEpoch { get; set; }
	VotvWorldSync peerSync;
	RealTimeSince sincePeerReport = 5;

	GameObject hudObject, modalObject;
	Panel modalRoot, menuPanel, hintPanel, dot, hud;
	Label help, toast;
	RealTimeUntil toastEnds;
	string menuKey;

	Action<Panel> modalBuild;
	Func<bool> modalValid;
	bool modalDirty;
	string modalKind;
	MouseVisibility previousMouse;
	bool previousLook;
	PlayerController modalPlayer;

	/// <summary>The last tumbling view, blended out over a second once we're up (mainPlayer's wakingup timeline).</summary>
	CameraView ragdollView;
	bool sawRagdoll;
	TimeSince sinceGotUp = 10;

	/// <summary>Current chair/seat the local player sits in; armed once use/jump are released so sitting never instantly ejects.</summary>
	BaseChair seatedIn;
	bool seatExitArmed;

	Func<bool> modeHook;
	Action<string, string> paperHook;
	Action<VotvPropMeta> containerHook;
	Func<VotvItemKind> heldKindHook;
	Func<int> heldModuleHook;
	Action consumeHook;
	Action<string> toastHook;
	Action<PlayerController, Vector3, string> ejectHook;
	Action<float, string> damageHook;
	Func<string, string, bool> eatHook;
	Action<GameObject> sleepHook;
	Func<float> staminaHook;
	Action<bool> restoreHook;
	Action<string, float, float> effectHook;

	protected override void OnAwake()
	{
		Ragdoll = new VotvRagdoll( this );
		Movement = new VotvMovement( this );
		Inventory = new VotvInventory( this );
		Interact = new VotvInteract( this );
		Tools = new VotvTools( this );
		Survival = new VotvSurvival( this );
		Effects = new VotvEffects( this );
		Dream = new VotvDream( this );
		Equipment = new VotvEquipment( this );
		Fishing = new VotvFishing( this );
		hotbar = new VotvHotbarUi( this );
	}

	protected override void OnStart()
	{
		VotvShared.IsVotvMode = modeHook = () => this.IsValid() && IsVotvMode;
		VotvShared.OpenPaper = paperHook = ( title, body ) => VotvPaperUi.Open( this, title, body );
		VotvShared.OpenContainer = containerHook = meta => VotvContainerUi.Open( this, meta );
		VotvStorage.Prune(); // containers a previous scene left behind
		// VotvAudio does this on maps with a base; sub-maps without one still need crates, drops and ropes synced.
		if ( Networking.IsHost && !Scene.IsEditor )
		{
			// MapInstance only spawns the top-level network objects. Publish the props
			// and stations nested under the map's snapshot groups as well.
			var map = GetComponentInParent<MapInstance>();
			if ( map.IsValid() )
				foreach ( var go in map.GameObject.GetAllObjects( enabled: false ).ToArray() )
					if ( go.IsValid() && go.NetworkMode == NetworkMode.Object && !go.Network.Active )
						go.NetworkSpawn();
			VotvWorldSync.SpawnSystems( Scene );
		}
	}

	Action<float> igniteHook;
	Action extinguishHook;
	Func<float, (float, float)> drainFuelHook;
	Func<string> heldNameHook;

	protected override void OnEnabled()
	{
		VotvShared.HeldItemKind = heldKindHook = () => Inventory.Equipped?.Kind ?? VotvItemKind.Generic;
		VotvShared.HeldModuleId = heldModuleHook = () => Inventory.Equipped?.ModuleId ?? 0;
		VotvShared.ConsumeHeldItem = consumeHook = () => Inventory.ConsumeEquipped();
		VotvShared.DrainHeldFuel = drainFuelHook = needed => Inventory.DrainEquippedFuel( needed );
		VotvShared.HeldItemName = heldNameHook = () => Inventory.Equipped?.PropId ?? Inventory.Equipped?.DisplayName;
		VotvShared.Toast = toastHook = message => Toast( message );
		VotvShared.DamagePlayer = damageHook = Survival.TakeDamage;
		VotvShared.EatFood = eatHook = Survival.Eat;
		VotvShared.SleepInBed = sleepHook = Survival.StartSleep;
		VotvShared.StaminaFactor = staminaHook = () => Survival.StaminaFactor;
		VotvShared.AddEffect = effectHook = ( id, strength, seconds ) => { if ( IsVotvMode ) Effects.Add( id, strength, seconds ); };
		VotvShared.IgniteLocal = igniteHook = seconds => { if ( IsVotvMode ) Effects.Ignite( seconds ); };
		VotvShared.ExtinguishLocal = extinguishHook = () => { if ( IsVotvMode ) Effects.Extinguish(); };
		VotvDayNight.Restored = restoreHook = OnRestored;
		VotvAtv.OnRiderEjected += ejectHook = OnEjected;
	}

	/// <summary>The host's admin heal (and cure) reached this machine: fix our own player.</summary>
	void OnRestored( bool clearEffects )
	{
		if ( !this.IsValid() || !Player.IsValid() ) return;
		if ( clearEffects ) Effects.Clear();
		else Survival.Refill();
		Toast( clearEffects ? "The host cleared everyone's status effects." : "The host healed everyone." );
	}

	/// <summary>Thrown off an ATV, in either mode.</summary>
	void OnEjected( PlayerController rider, Vector3 velocity, string reason )
	{
		if ( !this.IsValid() || !rider.IsValid() || rider.IsProxy || rider.Scene != Scene ) return;
		Player = rider;
		Ragdoll.Begin( rider, velocity, reason );
	}

	protected override void OnDisabled()
	{
		VotvAtv.OnRiderEjected -= ejectHook;
		// Before leaving VotV mode, which restores the speeds saved on entering it.
		Ragdoll?.Stop();
		// Another system may already own the hooks.
		if ( VotvShared.HeldItemKind == heldKindHook ) VotvShared.HeldItemKind = null;
		if ( VotvShared.HeldModuleId == heldModuleHook ) VotvShared.HeldModuleId = null;
		if ( VotvShared.ConsumeHeldItem == consumeHook ) VotvShared.ConsumeHeldItem = null;
		if ( VotvShared.DrainHeldFuel == drainFuelHook ) VotvShared.DrainHeldFuel = null;
		if ( VotvShared.HeldItemName == heldNameHook ) VotvShared.HeldItemName = null;
		if ( VotvShared.Toast == toastHook ) VotvShared.Toast = null;
		if ( VotvShared.DamagePlayer == damageHook ) VotvShared.DamagePlayer = null;
		if ( VotvShared.EatFood == eatHook ) VotvShared.EatFood = null;
		if ( VotvShared.SleepInBed == sleepHook ) VotvShared.SleepInBed = null;
		if ( VotvShared.StaminaFactor == staminaHook ) VotvShared.StaminaFactor = null;
		if ( VotvShared.AddEffect == effectHook ) VotvShared.AddEffect = null;
		if ( VotvShared.IgniteLocal == igniteHook ) VotvShared.IgniteLocal = null;
		if ( VotvShared.ExtinguishLocal == extinguishHook ) VotvShared.ExtinguishLocal = null;
		if ( VotvDayNight.Restored == restoreHook ) VotvDayNight.Restored = null;
		CloseModal();
		Dream?.End( false, silent: true );
		Dream?.ClearHud();
		SetMode( false );
		Tools?.Clear();
		Equipment?.Clear();
		Fishing?.Cancel();
		Survival?.ClearHud();
		Effects?.ClearHud();
		hotbar?.Clear();
		if ( hudObject.IsValid() ) hudObject.Destroy();
		hudObject = null;
	}

	protected override void OnDestroy()
	{
		VotvAtv.OnRiderEjected -= ejectHook;
		Ragdoll?.Stop();
		Dream?.End( false, silent: true );
		Dream?.ClearHud();
		VotvStorage.Prune();
		// A later scene's system may already own the hooks.
		if ( VotvShared.IsVotvMode == modeHook ) VotvShared.IsVotvMode = null;
		if ( VotvShared.OpenPaper == paperHook ) VotvShared.OpenPaper = null;
		if ( VotvShared.OpenContainer == containerHook ) VotvShared.OpenContainer = null;
	}

	internal void ExitVotvMode() => SetMode( false );

	void SetMode( bool votv )
	{
		if ( votv == IsVotvMode ) return;
		if ( votv && !Player.IsValid() ) return;
		IsVotvMode = votv;
		CloseModal();
		if ( votv ) Movement.Enter( Player );
		else
		{
			Dream?.End( false, silent: true );
			Survival.Cancel();
			Interact.Reset();
			Tools.Unequip();
			Movement.Exit();
		}
	}

	protected override void OnUpdate()
	{
		if ( Scene.IsEditor ) return;
		VotvKismet.Publish(); // the host's Blueprint opt-in set, for clients' next map build

		if ( !Player.IsValid() || Player.IsProxy )
			Player = Scene.GetAllComponents<PlayerController>().FirstOrDefault( p => !p.IsProxy );

		var typing = InputFocus.Current is TextEntry;
		var wasDown = Ragdoll.Active;
		// No key gets up from a faint or a death.
		Ragdoll.Update( !typing && !ModalOpen && !Survival.Down && Mouse.Visibility != MouseVisibility.Visible );

		if ( !Player.IsValid() )
		{
			// Dead or not spawned yet: the next controller gets tuned again, the mode itself sticks.
			seatedIn = null;
			seatExitArmed = false;
			CloseModal();
			Interact.Reset();
			Tools.Unequip();
			Movement.Exit();
			Dream.End( false, silent: true );
			Dream.ClearHud();
			Survival.Cancel();
			Survival.ClearHud();
			Effects.ClearHud();
			hotbar.Clear();
			if ( hudObject.IsValid() ) hud.Style.Display = DisplayMode.None;
			return;
		}

		UpdatePeerState();
		if ( IsVotvMode && Movement.Player != Player ) Movement.Enter( Player );
		// Ladder rung clanks work in both Sandbox and VotV modes.
		Movement.UpdateLadderAudio( Player );
		// Once per frame: it scans every computer.
		var computerFocused = ComputerFocused;

		// F7: the coop admin window, in either mode.
		if ( !typing && Input.Keyboard.Pressed( "f7" ) ) VotvAdminMenu.Toggle( this );

		// A key that closed a window this frame must not act again below (Tab would reopen the inventory).
		var hadModal = ModalOpen;
		if ( hadModal ) UpdateModal( typing );
		// While in VotV mode with no modal or computer focused, ESC opens the VotV Pause & Settings menu.
		else if ( IsVotvMode && !computerFocused && !typing && Input.EscapePressed )
		{
			Input.EscapePressed = false;
			VotvPauseMenu.Open( this );
		}
		// Not while down: the mode saves and restores the speeds the tumble has zeroed.
		else if ( !typing && !Ragdoll.Active && Input.Keyboard.Pressed( "p" ) && Mouse.Visibility != MouseVisibility.Visible )
			SetMode( !IsVotvMode );

		// Reliable seat exit in both Sandbox and VotV mode: Space or E stands up from chairs (never trapped by facing
		// desk controls, doors or adjacent bench seats), and E dismounts the ATV (Space stays the ATV handbrake).
		UpdateSeatExit( !hadModal && !ModalOpen && !typing && !computerFocused && !Ragdoll.Active && Mouse.Visibility != MouseVisibility.Visible );

		if ( IsVotvMode )
		{
			var free = !hadModal && !ModalOpen && !typing && !Ragdoll.Active && Mouse.Visibility != MouseVisibility.Visible;
			// Asleep at the start of the frame stays busy through it, so the key that woke us does nothing else.
			var busy = Survival.Busy;
			Survival.Update( free && !Movement.Climbing );
			busy |= Survival.Busy;
			free &= !busy && !Ragdoll.Active;
			// A focused monitor has WASD (panning coordinates or the radar), so the player stands still.
			Movement.Update( free, ModalOpen || busy || computerFocused );
			// A mantle holds the hands too, and the jump key is spent on it.
			if ( Movement.Climbing ) Input.Clear( "jump" );
			free &= !Movement.Climbing;
			// wasDown: the C that got us up must not flop us again.
			if ( free && !wasDown && !Movement.Seated && !Dream.Active && Input.Keyboard.Pressed( "c" ) )
				Ragdoll.Begin( Player, Player.Velocity + Rotation.FromYaw( Player.EyeAngles.yaw ).Forward * 90 + Vector3.Up * 60, "Ragdoll." );
			free &= !Ragdoll.Active;
			if ( free && !Movement.Seated && !Dream.Active && Input.Keyboard.Pressed( "tab" ) ) VotvInventoryUi.Open( this );
			// Tab is ours here; keep Sandbox's scoreboard from opening with it.
			Input.Clear( "score" );
			// Never while a window, the cursor, a monitor, or a nightmare has focus.
			if ( free && !ModalOpen && !computerFocused && !Dream.Active ) HotbarKeys();
			if ( !Dream.Active ) Interact.Update( free && !ModalOpen );
		}
		// C is Sandbox's context menu too; it's ours in VotV mode and while getting up.
		if ( IsVotvMode || wasDown || Ragdoll.Active ) Input.Clear( "inspectmenu" );

		Dream.Update();
		Equipment.Update( IsVotvMode && !ModalOpen && !Survival.Busy && !Dream.Active && !computerFocused );
		Fishing.Update();
		Tools.Update();
		ApplyExposure();
		UpdateHud();
		Survival.UpdateHud();
		Effects.UpdateHud();
		hotbar.Update( IsVotvMode && VotvSettings.ShowHotbar && !ModalOpen && !Survival.Busy && !Dream.Active && !computerFocused );
	}

	void UpdatePeerState()
	{
		if ( !Networking.IsClient || sincePeerReport < 1 ) return;
		sincePeerReport = 0;
		var sync = VotvWorldSync.Find( Scene );
		if ( sync != peerSync )
		{
			peerSync = sync;
			RestoredPeerEpoch = Guid.Empty;
		}
		if ( !sync.IsValid() ) return;
		if ( RestoredPeerEpoch == Guid.Empty ) sync.RequestPeerRestore();
		else sync.ReportPeer( RestoredPeerEpoch, Survival.Health, Survival.Food, Survival.Sleep, Inventory.ActiveSlot,
			string.Join( ",", Inventory.Hotbar.Select( item => item?.InventoryId.ToString() ?? "" ) ),
			string.Join( ",", Equipment.Worn.Select( item => item.InventoryId ) ) );
	}

	Tonemapping tonemapping;
	float appliedBrightness = -1f;

	void ApplyExposure()
	{
		var want = VotvSettings.Brightness;
		if ( MathF.Abs( appliedBrightness - want ) < 1e-4f && tonemapping.IsValid() ) return;
		if ( !tonemapping.IsValid() ) tonemapping = Scene.GetAllComponents<Tonemapping>().FirstOrDefault();
		if ( !tonemapping.IsValid() ) return;
		appliedBrightness = want;
		tonemapping.MinimumExposure = want;
		tonemapping.MaximumExposure = want;
	}

	static bool IsVehicleSeat( BaseChair seat ) => seat.IsValid() && (seat.GetComponentInParent<VotvAtv>() is not null
		|| seat.GameObject.Components.GetAll<Component>( FindMode.InSelf | FindMode.InAncestors ).Any( c => c.GetType().Name.Contains( "Vehicle", StringComparison.OrdinalIgnoreCase ) ));

	void UpdateSeatExit( bool free )
	{
		var seat = Player.GetComponentInParent<BaseChair>();
		if ( seat != seatedIn )
		{
			var left = seatedIn;
			seatedIn = seat;
			seatExitArmed = false;
			if ( !seat.IsValid() && left.IsValid() && !IsVehicleSeat( left ) ) Movement.Unembed( Player );
		}
		if ( !seat.IsValid() ) return;
		if ( !Input.Down( "use" ) && !Input.Down( "jump" ) ) seatExitArmed = true;
		if ( !seatExitArmed || !free ) return;

		var vehicle = IsVehicleSeat( seat );
		var leave = vehicle
			? (IsVotvMode || seat.GetComponentInParent<VotvAtv>() is not null) && Input.Pressed( "use" )
			: Input.Pressed( "jump" ) || Input.Pressed( "use" );
		if ( !leave ) return;

		Player.StopPressing();
		seat.AskToLeave( Player );
		if ( Networking.IsHost && Player.GetComponentInParent<BaseChair>() == seat ) seat.Eject( Player );
		if ( Player.GetComponentInParent<BaseChair>() == null )
		{
			seatedIn = null;
			seatExitArmed = false;
			if ( !vehicle ) Movement.Unembed( Player );
		}
		Input.Clear( "use" );
		Input.Clear( "jump" );
	}

	void HotbarKeys()
	{
		for ( var slot = 0; slot < VotvInventory.HotbarSize; slot++ )
		{
			if ( !Input.Keyboard.Pressed( $"{slot + 1}" ) ) continue;
			Inventory.SelectSlot( slot );
			return;
		}
	}

	protected override void OnFixedUpdate()
	{
		if ( Scene.IsEditor ) return;
		if ( IsVotvMode ) Movement.FixedUpdate();
		Interact.FixedUpdate();
		Tools.FixedUpdate();
		Ragdoll.FixedUpdate();
	}

	int ICameraModifier.CameraOrder => 150;

	void ICameraModifier.ModifyCamera( CameraComponent camera, ref CameraView view )
	{
		if ( camera != Scene.Camera ) return;
		if ( Ragdoll.Tumbling && Player.IsValid() && !Player.ThirdPerson )
		{
			view.Position = Ragdoll.CameraPosition;
			view.Rotation = Ragdoll.CameraRotation;
			ragdollView = view;
			sawRagdoll = true;
			return;
		}
		if ( sawRagdoll )
		{
			sawRagdoll = false;
			// Not after a respawn or teleport: the camera would fly across the map.
			sinceGotUp = view.Position.Distance( ragdollView.Position ) < 150 ? 0 : 10;
		}
		if ( IsVotvMode )
		{
			if ( Survival.Sleeping )
			{
				Survival.SleepCamera( ref view );
				return;
			}
			Movement.Bob( ref view );
			Movement.Zoom( ref view );
			Effects.Camera( ref view );
			Tools.PunchCamera( ref view );
			if ( Dream.Active ) Dream.Camera( ref view );
		}
		if ( sinceGotUp < 1 && Player.IsValid() && !Player.ThirdPerson )
		{
			var t = sinceGotUp * sinceGotUp * (3 - 2 * sinceGotUp);
			view.Position = Vector3.Lerp( ragdollView.Position, view.Position, t );
			view.Rotation = Rotation.Slerp( ragdollView.Rotation, view.Rotation, t );
		}
	}

	void ICameraModifier.PostCameraSetup( CameraComponent camera, in CameraView view )
	{
		if ( camera != Scene.Camera ) return;
		Movement.PlaceFlashlight( view );
		Tools.PlaceHeld( camera, view );
	}

	// ---------------------------------------------------------------- modal windows

	internal bool ModalOpen => modalObject.IsValid();
	internal string ModalKind => ModalOpen ? modalKind : null;

	/// <summary>Shows one window with the cursor. <paramref name="build"/> reruns after <see cref="RebuildModal"/>.</summary>
	internal void OpenModal( string kind, Action<Panel> build, Func<bool> valid = null )
	{
		if ( !Player.IsValid() ) return;
		CloseModal();
		Interact.Reset();
		modalKind = kind;
		modalBuild = build;
		modalValid = valid;
		modalPlayer = Player;
		previousMouse = Mouse.Visibility;
		previousLook = Player.UseLookControls;
		Mouse.Visibility = MouseVisibility.Visible;
		Player.UseLookControls = false;
		modalObject = new GameObject( true, "VotV " + kind ) { NetworkMode = NetworkMode.Never };
		var screen = modalObject.AddComponent<ScreenPanel>();
		screen.ZIndex = 200;
		modalRoot = screen.GetPanel();
		VotvUi.Style( modalRoot );
		modalDirty = true;
		UpdateModal( true );
	}

	internal void RebuildModal() => modalDirty = true;

	void UpdateModal( bool typing )
	{
		if ( Input.EscapePressed )
		{
			Input.EscapePressed = false;
			CloseModal();
			return;
		}
		// ui_safe.OnKeyUp quits on Tab as well as Escape.
		if ( !typing && modalKind is ("inventory" or VotvSafe.ModalKind) && Input.Keyboard.Pressed( "tab" ) )
		{
			CloseModal();
			return;
		}
		if ( modalValid?.Invoke() == false ) { CloseModal(); return; }
		// Rebuilt here, not in the click handler, so a button never deletes itself while handling its click.
		if ( !modalDirty || modalRoot == null ) return;
		modalDirty = false;
		modalRoot.DeleteChildren( true );
		modalBuild( modalRoot );
	}

	internal void CloseModal()
	{
		if ( !modalObject.IsValid() ) return;
		Mouse.Visibility = previousMouse;
		if ( modalPlayer.IsValid() ) modalPlayer.UseLookControls = previousLook;
		modalObject.Destroy();
		modalObject = null;
		modalBuild = null;
		modalValid = null;
	}

	// ---------------------------------------------------------------- HUD

	internal void Toast( string text )
	{
		if ( !hudObject.IsValid() ) return;
		toast.Text = text;
		toastEnds = 3f;
	}

	void BuildHud()
	{
		hudObject = new GameObject( true, "VotV HUD" ) { NetworkMode = NetworkMode.Never };
		var screen = hudObject.AddComponent<ScreenPanel>();
		screen.ZIndex = 90;
		var root = screen.GetPanel();
		VotvUi.Style( root );
		hud = root.Add.Panel( "hud" );
		hintPanel = hud.Add.Panel( "corner" );
		help = hintPanel.Add.Label( "", "help" );
		dot = hud.Add.Panel( "dot" );
		menuPanel = hud.Add.Panel( "menu" );
		toast = hud.Add.Label( "", "toast" );
		menuKey = null;
		toastEnds = 0;
	}

	void UpdateHud()
	{
		if ( !hudObject.IsValid() ) BuildHud();
		hud.Style.Display = DisplayMode.Flex;
		var votv = IsVotvMode;
		hintPanel.SetClass( "faint", !votv );
		VotvUi.Show( hintPanel, (!votv || VotvSettings.ShowHints) && !Survival.Sleeping && !Dream.Active );
		VotvUi.Set( help, votv ? "VOTV MODE [P]  |  ESC Menu  |  1-9 Hotbar  |  TAB Inventory  |  F Flashlight  |  X Zoom  |  RMB Grab  |  F7 Admin" : "[P] VotV Mode  |  [F7] Admin" );
		if ( Ragdoll.Active && !Survival.Down && !Survival.JustHurt )
		{
			// Re-armed every frame, so it clears as soon as we're up.
			toast.Text = Ragdoll.Hint;
			toastEnds = .1f;
		}
		else if ( seatedIn.IsValid() && !IsVehicleSeat( seatedIn ) && !ModalOpen && !Survival.Busy )
		{
			toast.Text = "E or SPACE: Stand up";
			toastEnds = .1f;
		}
		VotvUi.Show( dot, votv && VotvSettings.ShowCrosshair && !ModalOpen && !Survival.Sleeping );
		dot.Style.Opacity = VotvSettings.CrosshairOpacity;
		VotvUi.Show( toast, toastEnds > 0 );

		var rows = votv && !ModalOpen ? Interact.Menu : null;
		var key = rows == null || rows.Count == 0 ? "" : $"{Interact.Title}|{Interact.Selected}|{string.Join( ",", rows.Select( r => r.Label ) )}";
		if ( key == menuKey ) return;
		menuKey = key;
		menuPanel.DeleteChildren( true );
		VotvUi.Show( menuPanel, key.Length > 0 );
		if ( key.Length == 0 ) return;
		menuPanel.Add.Label( Interact.Title, "menu-title" );
		for ( var i = 0; i < rows.Count; i++ )
			menuPanel.Add.Label( i == Interact.Selected ? $"> {rows[i].Label}  [E]" : $"   {rows[i].Label}", i == Interact.Selected ? "menu-row sel" : "menu-row" );
	}
}
