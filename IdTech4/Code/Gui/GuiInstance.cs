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

	public string Get( string name ) => values.GetValueOrDefault( name ) ?? "";

	public void Set( string name, string value )
	{
		values[name] = value ?? "";
		numbers.Remove( name );
	}

	/// <summary>A part of a value read as numbers split by spaces or commas, or 0.</summary>
	public float Number( string name, int part )
	{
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

	public GuiInstance( GuiDecl decl, GuiState state )
	{
		Decl = decl;
		State = state ?? new GuiState();
		Desktop = new GuiWindow( this, decl.Desktop, null );
		foreach ( var window in Desktop.All )
			windows.TryAdd( window.Name, window );
		Desktop.Assign();
		// From the window parser (0x5459f8): the desktop's nocursor sets the flag that showCursor changes.
		NoCursor = (Desktop.Get( "nocursor" )?[0] ?? 0) != 0;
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

	/// <summary>Runs it at a time in milliseconds. Gives whether it ran, which is at most every 16 ms, as in the game.</summary>
	public bool Tick( float time )
	{
		DrawTime = time;
		if ( !Desktop.WouldTick( time ) )
			return false;
		Time = time;
		return Desktop.Tick( time );
	}

	/// <summary>
	/// The variable a name means, from a window: <c>Window::name</c> in that window, otherwise one of the window's own.
	/// The GUI's state isn't a variable (see <see cref="ReadState"/>).
	/// </summary>
	public GuiVariable Find( GuiWindow from, GuiRef name, bool make = false )
	{
		if ( name.IsState )
			return null;
		var window = name.Window is null ? from : FindWindow( name.Window );
		return window?.Get( name.Name, make );
	}

	public float ReadState( GuiRef name, int part )
	{
		return name.IsState ? State.Number( name.Name, part ) : 0;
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
	public string MoveMouse( float dx, float dy )
	{
		CursorX = MathF.Max( CursorX + dx, 0 );
		CursorY = MathF.Max( CursorY + dy, 0 );
		if ( dx != -2000 && dy != -2000 && Desktop.Visible[0] != 0 && (Desktop.Get( "noevents" )?[0] ?? 0) == 0 )
			Desktop.RouteMouse( CursorX, CursorY );
		return TakeCommands();
	}

	/// <summary>Puts the cursor at a point, as the game does each frame it's looked at: into the corner, then there.</summary>
	public string MoveCursorTo( float x, float y )
	{
		var first = MoveMouse( -2000, -2000 );
		var second = MoveMouse( x, y );
		return first.Length == 0 ? second : second.Length == 0 ? first : first + " ; " + second;
	}

	/// <summary>The first mouse button went down or up at the cursor. Gives the commands the windows' scripts gave.</summary>
	public string MouseButton( bool down )
	{
		bool ran = false;
		Desktop.MouseButton( down, CursorX, CursorY, ref ran );
		return TakeCommands();
	}

	/// <summary>
	/// It gained or lost focus, from Activate (0x53f2d0): <c>onActivate</c> or <c>onDeactivate</c> runs in every window.
	/// Gives the commands their scripts gave.
	/// </summary>
	public string Activate( bool active )
	{
		IsActive = active;
		Desktop.Activate( active );
		return TakeCommands();
	}

	/// <summary>
	/// Its entity was triggered, from Trigger (0x53eba0): <c>onTrigger</c> runs in every window. The game doesn't carry out
	/// commands given then, so they're dropped.
	/// </summary>
	public void Trigger()
	{
		Desktop.Trigger();
		TakeCommands();
	}

	/// <summary>A named event (<c>onNamedEvent</c>) for every window that has it. Gives the commands their scripts gave.</summary>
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
