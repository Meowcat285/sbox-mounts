using System.Text.Json.Nodes;
using IdTech4.Formats;

namespace IdTech4.Gui;

/// <summary>
/// A GUI's state: the values the game gives it, which its windows read as <c>gui::name</c>. From gamex86.dll
/// (0x1001d1f0): an entity's keys that start with <c>gui_parm</c> are copied in under their own names, and
/// <c>gui_noninteractive</c> as <c>noninteractive</c>.
/// </summary>
public sealed class GuiState
{
	readonly Dictionary<string, string> values = new( StringComparer.OrdinalIgnoreCase );

	/// <summary>Values read as numbers, worked out once for each value (expressions read them every tick).</summary>
	readonly Dictionary<string, float[]> numbers = new( StringComparer.OrdinalIgnoreCase );

	public string Get( string name ) => values.GetValueOrDefault( Resolve( name ) ) ?? "";

	/// <summary>
	/// What a name stands for: one that starts with <c>*</c> is the state named by the state after it. The GUIs of doors that
	/// need something read <c>gui::*gui_parm7</c>: their entity's <c>gui_parm7</c> is the item's name, and a player who
	/// carries it gives the GUI a state of that name.
	/// </summary>
	string Resolve( string name ) => name.StartsWith( '*' ) ? values.GetValueOrDefault( name[1..] ) ?? "" : name;

	public void Set( string name, string value )
	{
		values[name] = value ?? "";
		numbers.Remove( name );
	}

	/// <summary>A part of a value read as numbers split by spaces or commas, or 0.</summary>
	public float Number( string name, int part )
	{
		name = Resolve( name );
		if ( !numbers.TryGetValue( name, out var parts ) )
			numbers[name] = parts = GuiVariable.ParseNumbers( Get( name ) );
		return part < parts.Length ? parts[part] : 0;
	}

	public IReadOnlyDictionary<string, string> Values => values;

	/// <summary>The state an entity's keys give a GUI.</summary>
	public static GuiState FromEntity( IEnumerable<KeyValuePair<string, string>> keys )
	{
		var state = new GuiState();
		foreach ( var (key, value) in keys )
		{
			if ( key.StartsWith( "gui_parm", StringComparison.OrdinalIgnoreCase ) )
				state.Set( key, value );
			else if ( key.Equals( "gui_noninteractive", StringComparison.OrdinalIgnoreCase ) )
				state.Set( "noninteractive", Lexer.TryParse( value, out float on ) && on != 0 ? "1" : "0" );
		}
		return state;
	}
}

/// <summary>
/// The keys GUIs here hear of: the arrows, page up and down, and the wheel, which only a list takes (as its up and down
/// arrows, 0x535990).
/// </summary>
public enum GuiKey { Up, Down, PageUp, PageDown, WheelUp, WheelDown }

/// <summary>
/// A GUI that's running: its windows, its time and its state. Time is the GUI's own, in milliseconds, which is the
/// game's time where it's shown (so GUIs that are the same file stay in step, as the game shares those that have no
/// <c>gui_parm</c>s). It runs only while it's drawn, as in the game; then whatever was due runs at once.
/// </summary>
public sealed class GuiInstance
{
	public GuiDecl Decl { get; }
	public GuiState State { get; }
	public GuiWindow Desktop { get; }
	public float Time { get; private set; }

	/// <summary>Script commands the GUI doesn't carry out itself (<c>localSound</c>, <c>resetCinematics</c> …), for whoever wants them.</summary>
	public Action<GuiWindow, GuiCommand.Other> OnCommand { get; set; }

	readonly Dictionary<string, GuiWindow> windows = new( StringComparer.OrdinalIgnoreCase );

	/// <summary>
	/// The window whose expressions were worked out last. Doom3.exe keeps one set of worked-out values for the whole
	/// GUI (0x172aed0, owner 0x172eed0), and a script's <c>if</c> uses them as they are while they're its window's
	/// (<see cref="GuiWindow.Run"/>).
	/// </summary>
	internal GuiWindow RegisterOwner { get; set; }

	public GuiInstance( GuiDecl decl, GuiState state )
	{
		Decl = decl;
		State = state ?? new GuiState();
		Desktop = new GuiWindow( this, decl.Desktop, null );
		foreach ( var window in Desktop.All )
			windows.TryAdd( window.Name, window );
		Desktop.Assign();
		// From the window parser (0x5459f8): the desktop's nocursor sets the flag that showCursor changes.
		NoCursor = StartsWithoutCursor;
	}

	bool StartsWithoutCursor => (Desktop.Get( "nocursor" )?[0] ?? 0) != 0;

	// ---- Saves

	/// <summary>
	/// What has changed since it was made, or null: its <c>state</c>, less what <paramref name="isGiven"/> says a new one
	/// gets anyway, and its <c>windows</c> by their place in <see cref="Windows"/> (names can come twice), as
	/// <see cref="GuiWindow.WriteState"/> writes them.
	/// </summary>
	public JsonObject WriteState( float now, Func<string, string, bool> isGiven )
	{
		var json = new JsonObject();
		var state = new JsonObject();
		foreach ( var (name, value) in State.Values )
			if ( !isGiven( name, value ) )
				state[name] = value;
		if ( state.Count > 0 )
			json["state"] = state;
		var changed = new JsonObject();
		int index = 0;
		foreach ( var window in Windows )
		{
			if ( window.WriteState( now ) is { } one )
				changed[index.ToString()] = one;
			index++;
		}
		if ( changed.Count > 0 )
			json["windows"] = changed;
		if ( NoCursor != StartsWithoutCursor )
			json["noCursor"] = NoCursor;
		return json.Count > 0 ? json : null;
	}

	/// <summary>Takes what <see cref="WriteState"/> wrote, into one that was just made. Throws if it's another GUI's.</summary>
	public void LoadState( JsonObject json, float now )
	{
		foreach ( var (name, value) in json["state"] as JsonObject ?? [] )
			State.Set( name, (string)value );
		var all = Windows.ToArray();
		foreach ( var (index, window) in json["windows"] as JsonObject ?? [] )
			all[int.Parse( index )].LoadState( window.AsObject(), now );
		if ( (bool?)json["noCursor"] is { } noCursor )
			NoCursor = noCursor;
	}

	public IEnumerable<GuiWindow> Windows => Desktop.All;

	/// <summary>What windows draw with; one that has none of them, and that no script gives any, only holds others.</summary>
	static readonly HashSet<string> DrawnProperties = ["background", "backcolor", "bordersize", "bordercolor", "text"];

	HashSet<GuiWindow> drawing;

	/// <summary>Whether a window can ever draw anything itself: the file gives it, or a script can set, something it draws with.</summary>
	public bool CanDraw( GuiWindow window )
	{
		if ( drawing is null )
		{
			drawing = [];
			foreach ( var w in Windows )
			{
				if ( w.Decl.Properties.Any( x => DrawnProperties.Contains( x.Name ) ) )
					drawing.Add( w );
				var scripts = w.Decl.Timeline.Select( x => x.Script ).Concat( w.Decl.Events.Values ).Concat( w.Decl.NamedEvents.Values );
				foreach ( var command in scripts.SelectMany( Flatten ) )
				{
					var target = command switch { GuiCommand.Set s => s.Target, GuiCommand.Transition t => t.Target, _ => default };
					if ( target.Name is null || target.IsState || !DrawnProperties.Contains( target.Name ) )
						continue;
					if ( (target.Window is null ? w : FindWindow( target.Window )) is { } set )
						drawing.Add( set );
				}
			}
		}
		// A list draws the rows the state gives it.
		return drawing.Contains( window ) || window.IsList;
	}

	static IEnumerable<GuiCommand> Flatten( GuiCommand[] script ) =>
		script.SelectMany( x => x is GuiCommand.If branch ? Flatten( branch.Then ).Concat( Flatten( branch.Else ) ) : [x] );

	public GuiWindow FindWindow( string name ) => windows.GetValueOrDefault( name );

	/// <summary>The time materials are drawn at, in milliseconds, which goes on every frame between ticks.</summary>
	public float DrawTime { get; private set; }

	/// <summary>
	/// Runs it at a time in milliseconds, to be drawn. Gives whether it ran, which is at most every 16 ms, as in the game.
	/// Commands its scripts give then are lost, as in the game, which only takes those of an event (<see cref="Run"/>):
	/// in dhewm3 a panel's timeline that nobody has focused gives its commands to no one, then or later.
	/// </summary>
	public bool Tick( float time )
	{
		bool ran = Advance( time );
		commands.Clear();
		return ran;
	}

	bool Advance( float time )
	{
		DrawTime = time;
		if ( !Desktop.WouldTick( time ) )
			return false;
		Time = time;
		return Desktop.Tick( time );
	}

	/// <summary>
	/// An event at a time in milliseconds, from HandleEvent (0x53ea60, 0x54f520): it runs up to then first, so the event
	/// meets the windows as they are now and what it starts begins now. With nothing to do, it's the event the game sends
	/// each frame to a GUI that a player has focused, which is how a timeline's commands are carried out when they're due.
	/// Gives the commands of both, the timelines' and the event's.
	/// </summary>
	public string Run( float time, Action action = null )
	{
		commands.Clear();
		Advance( time );
		action?.Invoke();
		return TakeCommands();
	}

	/// <summary>
	/// The variable a name means, from a window: <c>Window::name</c> in that window, otherwise one of the window's own.
	/// The GUI's state isn't a variable (see <see cref="ReadState"/>).
	/// </summary>
	/// <remarks>
	/// Another window can't reach the variables a simple window (<see cref="GuiWindow.IsSimple"/>) has beyond its drawing
	/// ones: checked with dhewm3, they read 0 and a <c>set</c> of one does nothing, whether its file declares it or not
	/// (test GUIs), while gasline.gui's <c>"ButtonPadLine::mouseover"</c>, whose window has scripts, works.
	/// </remarks>
	public GuiVariable Find( GuiWindow from, GuiRef name, bool make = false )
	{
		if ( name.IsState )
			return null;
		var window = name.Window is null ? from : FindWindow( name.Window );
		if ( window is not null && window != from && window.IsSimple && !SimpleVariables.Contains( name.Name ) )
			return null;
		return window?.Get( name.Name, make );
	}

	/// <summary>
	/// What another window can name in a simple window: its drawing variables. <c>visible</c> was checked with dhewm3
	/// (a test GUI); the rest are assumed from what a simple window draws.
	/// </summary>
	static readonly HashSet<string> SimpleVariables = new( StringComparer.OrdinalIgnoreCase )
	{
		"visible", "rect", "backcolor", "matcolor", "forecolor", "bordercolor", "textscale", "rotate", "text", "background",
	};

	/// <summary>
	/// A state value in an expression: its first number, whichever part of a vector the expression is for. Checked with
	/// dhewm3 on bfg.gui's <c>rect 125,419 - ( "gui::powerlevel" * 125 ),360,155</c>: powerlevel 0.5 puts it at 356.5,
	/// and "0.2 0.8 0.4 0.6" at 394, so the second part reads the first number (reading the second leaves the charge bar
	/// still). A vector that is just a state value follows all of it (<see cref="GuiVariable"/>).
	/// </summary>
	public float ReadState( GuiRef name, int part )
	{
		return name.IsState ? State.Number( name.Name, 0 ) : 0;
	}

	// Interaction, from Doom3.exe's idUserInterfaceLocal (vtable 0x77cd7c) and window code (vtable 0x77d1f4).

	/// <summary>Where the cursor is, in the GUI's 640 by 480.</summary>
	public float CursorX { get; private set; }
	public float CursorY { get; private set; }

	/// <summary>
	/// Whether the cursor is drawn as the hand rather than the arrow with the cursor at a point of the GUI (in its 640 by
	/// 480): over a window with <c>onAction</c> that would hear of the cursor (<see cref="GuiWindow.HandAt"/>), with the
	/// desktop shown and taking events as for a move (0x53ea60). Nothing is kept, so each player's cursor can differ.
	/// </summary>
	public bool HandAt( float x, float y ) => Desktop.Visible[0] != 0 && (Desktop.Get( "noevents" )?[0] ?? 0) == 0 && Desktop.HandAt( x, y );

	/// <summary>Whether it's been activated (focused) and not deactivated since; the cursor is drawn only then.</summary>
	public bool IsActive { get; private set; }

	/// <summary>The desktop's <c>nocursor</c> flag, which <c>showCursor</c> scripts turn off and on.</summary>
	public bool NoCursor { get; set; }

	bool? hasAction;

	/// <summary>
	/// Whether a player can focus it, from StateChanged (0x53f260): a window in it has <c>onAction</c> and its state's
	/// <c>noninteractive</c> (the entity's <c>gui_noninteractive</c>) isn't set.
	/// </summary>
	public bool IsInteractive => (hasAction ??= Desktop.HasAction) && State.Number( "noninteractive", 0 ) == 0;

	/// <summary>
	/// Whether the cursor is drawn, from the desktop's Redraw (0x550266): while it's active, unless <c>nocursor</c> or
	/// the desktop's <c>hidecursor</c> is set.
	/// </summary>
	public bool ShowsCursor => IsActive && !NoCursor && (Desktop.Get( "hidecursor" )?[0] ?? 0) == 0;

	readonly System.Text.StringBuilder commands = new();

	internal int CommandLength => commands.Length;

	/// <summary>A command for the game, from a script's <c>set "cmd"</c> or <c>runScript</c>; they're joined with ';' as the game joins them.</summary>
	internal void AddCommand( string command )
	{
		if ( string.IsNullOrWhiteSpace( command ) )
			return;
		if ( commands.Length > 0 )
			commands.Append( " ; " );
		commands.Append( command );
	}

	/// <summary>The commands the scripts gave since the last time, for the game to carry out.</summary>
	string TakeCommands()
	{
		var taken = commands.ToString();
		commands.Clear();
		return taken;
	}

	/// <summary>
	/// The mouse moved by this much, from HandleEvent (0x53ea60): the cursor moves, kept from going below 0, and windows
	/// under it hear of it. A move of -2000 on either axis, which the game sends to put the cursor in the corner before
	/// moving it to where the player looks, only moves it. Gives the commands the windows' scripts gave.
	/// </summary>
	public string MoveMouse( float time, float dx, float dy ) => Run( time, () => Move( dx, dy ) );

	void Move( float dx, float dy )
	{
		CursorX = MathF.Max( CursorX + dx, 0 );
		CursorY = MathF.Max( CursorY + dy, 0 );
		if ( dx != -2000 && dy != -2000 && Dragging is { } dragged )
			dragged.DragScroller( CursorY );
		else if ( dx != -2000 && dy != -2000 && Desktop.Visible[0] != 0 && (Desktop.Get( "noevents" )?[0] ?? 0) == 0 )
			Desktop.RouteMouse( CursorX, CursorY );
	}

	/// <summary>Puts the cursor at a point, as the game does each frame it's looked at: into the corner, then there.</summary>
	public string MoveCursorTo( float time, float x, float y ) => Run( time, () =>
	{
		Move( -2000, -2000 );
		Move( x, y );
	} );

	/// <summary>The first mouse button went down or up at the cursor. Gives the commands the windows' scripts gave.</summary>
	public string MouseButton( float time, bool down ) => Run( time, () =>
	{
		bool ran = false;
		Dragging = null;
		var focused = Focused;
		Focused = null;
		Desktop.MouseButton( down, CursorX, CursorY, ref ran );
		Focused ??= focused;
	} );

	/// <summary>
	/// The second mouse button went down at the cursor: the scroll bar of a list or edit field under the cursor moves a
	/// step (<see cref="GuiWindow.ScrollerClick2"/>), and that list or edit field takes the focus, as the window code gives
	/// it for this button too (0x54f8eb). Nothing else of the second button is followed (no scripts: the PDA has none for
	/// it). Gives whether a scroll bar took it.
	/// </summary>
	public bool MouseButton2()
	{
		var window = Desktop.ScrollerUnder( CursorX, CursorY );
		if ( window is null )
			return false;
		Focused = window;
		window.ScrollerClick2( CursorY );
		return true;
	}

	/// <summary>
	/// The window that hears of keys: the list or edit field last clicked (0x54f520 gives focus to a window that can take
	/// it when the mouse goes down on it). None until one is clicked.
	/// </summary>
	public GuiWindow Focused { get; internal set; }

	/// <summary>The window whose scroll bar is held: the cursor moves its thumb until the button goes up (0x53e4f0).</summary>
	internal GuiWindow Dragging { get; set; }

	/// <summary>
	/// A key went down, from HandleEvent: the focused window hears of it (0x54fa72..0x54fc51 give keys to the focus
	/// 0x540dd0). <paramref name="ctrl"/>: a Ctrl key is held. Gives whether a window took it and the commands their
	/// scripts gave.
	/// </summary>
	public (bool Taken, string Commands) Key( float time, GuiKey key, bool ctrl = false )
	{
		bool taken = false;
		var given = Run( time, () => taken = Focused is { } focused && focused.Visible[0] != 0 && focused.Key( key, ctrl ) );
		return (taken, given);
	}

	/// <summary>
	/// Finds fonts by the names windows give (<c>font "fonts/an"</c>), for what depends on how tall text is (list rows,
	/// scrolling); without it lines are taken as 16 high.
	/// </summary>
	public Func<string, GuiFont> Fonts { get; set; }

	/// <summary>
	/// It gained or lost focus, from Activate (0x53f2d0): <c>onActivate</c> or <c>onDeactivate</c> runs in every window.
	/// The game sets the GUI's time first but doesn't run it, so what they start begins at <paramref name="time"/>.
	/// Gives the commands their scripts gave.
	/// </summary>
	public string Activate( float time, bool active )
	{
		Time = time;
		IsActive = active;
		Desktop.Activate( active );
		return TakeCommands();
	}

	/// <summary>
	/// Its entity was triggered, from Trigger (0x53eba0): <c>onTrigger</c> runs in every window. The game doesn't carry out
	/// commands given then, so they're dropped. It sets the time as <see cref="Activate"/> does.
	/// </summary>
	public void Trigger( float time )
	{
		Time = time;
		Desktop.Trigger();
		TakeCommands();
	}

	/// <summary>
	/// A named event (<c>onNamedEvent</c>) for every window that has it. Gives the commands their scripts gave. The game
	/// gives it no time (0x53eb80), so what it starts begins when the GUI last ran: one that's drawn every frame there but
	/// rests here has to be ticked first.
	/// </summary>
	public string NamedEvent( string name )
	{
		Desktop.RunNamedEvent( name );
		return TakeCommands();
	}

	/// <summary>A script's <c>set</c>: of the GUI's state for <c>gui::</c>, otherwise of a window's variable.</summary>
	public void Set( GuiWindow from, GuiRef target, string value )
	{
		if ( target.IsState )
		{
			State.Set( target.Name, value );
			return;
		}
		Find( from, target, make: true )?.Set( value, this, from );
	}
}
