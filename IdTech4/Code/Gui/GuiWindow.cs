using IdTech4.Formats;

namespace IdTech4.Gui;

/// <summary>
/// A window of a running GUI: its variables, its timeline and the windows inside it. Made from a
/// <see cref="GuiWindowDecl"/>, one per GUI that's shown. How it runs is from Doom3.exe (window Time 0x54f440,
/// timeline 0x5447f0, resetTime 0x542030, client rects 0x5419d0, Redraw 0x54fe40).
/// </summary>
public sealed class GuiWindow : IGuiScope
{
	/// <summary>Properties that are vectors of four; the rest are numbers, but for <see cref="TextProperties"/>.</summary>
	static readonly HashSet<string> VectorProperties = ["rect", "forecolor", "backcolor", "bordercolor", "matcolor", "hovercolor", "shear"];

	static readonly HashSet<string> TextProperties = ["text", "background", "font", "comment", "name", "cvar", "choices", "values", "listname",
		"gui", "cvargroups", "play", "model", "anim", "choicevar", "thumbshader", "cursorvar", "liststyle", "tabstops", "tabaligns",
		"tabtypes", "tabiconsizes", "tabiconvoffset", "focuscolor", "cmd", "updategroup", "lightcolor", "bind", "seperatorlines"];

	public GuiInstance Gui { get; }
	public GuiWindowDecl Decl { get; }
	public GuiWindow Parent { get; }
	public List<GuiWindow> Children { get; } = [];
	public string Name => Decl.Name;

	readonly Dictionary<string, GuiVariable> variables = [];
	readonly bool[] pending;
	float timelineStart = -1;
	float lastTime = float.NegativeInfinity;

	// Read every frame for drawing, so kept rather than looked up.
	public GuiVariable RectVar { get; }
	public GuiVariable Visible { get; }
	public GuiVariable ForeColor { get; }
	public GuiVariable BackColor { get; }
	public GuiVariable BorderColor { get; }
	public GuiVariable MatColor { get; }
	public GuiVariable Background { get; }
	public GuiVariable Text { get; }
	public GuiVariable TextScale { get; }
	public GuiVariable Rotate { get; }
	public GuiVariable Shear { get; }
	public GuiVariable NoTime { get; }

	public GuiWindow( GuiInstance gui, GuiWindowDecl decl, GuiWindow parent )
	{
		Gui = gui;
		Decl = decl;
		Parent = parent;
		pending = new bool[decl.Timeline.Count];
		Array.Fill( pending, true );

		// Defaults for what's drawn. Not checked against the game: text scale 0.35, white text and material, the rest
		// zero and visible.
		RectVar = Add( "rect", new GuiVariable( GuiVariableKind.Vector ) );
		Visible = Add( "visible", new GuiVariable( GuiVariableKind.Number, 1 ) );
		ForeColor = Add( "forecolor", new GuiVariable( GuiVariableKind.Vector, 1, 1, 1, 1 ) );
		BackColor = Add( "backcolor", new GuiVariable( GuiVariableKind.Vector ) );
		BorderColor = Add( "bordercolor", new GuiVariable( GuiVariableKind.Vector ) );
		MatColor = Add( "matcolor", new GuiVariable( GuiVariableKind.Vector, 1, 1, 1, 1 ) );
		Background = Add( "background", new GuiVariable( "" ) );
		Text = Add( "text", new GuiVariable( "" ) );
		TextScale = Add( "textscale", new GuiVariable( GuiVariableKind.Number, 0.35f ) );
		Rotate = Add( "rotate", new GuiVariable( GuiVariableKind.Number ) );
		Shear = Add( "shear", new GuiVariable( GuiVariableKind.Vector ) );
		NoTime = Add( "notime", new GuiVariable( GuiVariableKind.Number ) );
		Add( "matscalex", new GuiVariable( GuiVariableKind.Number, 1 ) );
		Add( "matscaley", new GuiVariable( GuiVariableKind.Number, 1 ) );
		Add( "font", new GuiVariable( "" ) );

		foreach ( var child in decl.Children )
			Children.Add( new GuiWindow( gui, child, this ) );
	}

	GuiVariable Add( string name, GuiVariable variable )
	{
		variables[name] = variable;
		return variable;
	}

	static GuiVariable Make( string name, int declaredParts )
	{
		if ( TextProperties.Contains( name ) )
			return new GuiVariable( "" );
		return declaredParts > 1 || VectorProperties.Contains( name )
			? new GuiVariable( GuiVariableKind.Vector )
			: new GuiVariable( GuiVariableKind.Number );
	}

	/// <summary>
	/// Gives the variables the values the file gives them, once all windows exist so they can follow each other.
	/// Variables the file declares (<c>float "runonce" 1</c>) start at 0 whatever value is written after them: checked
	/// with dhewm3 on test GUIs (quoted and bare names, <c>definefloat</c>, an expression, in a child window) and on
	/// the game's storagecontrol.gui, whose <c>onEvent</c> only does what the game shows if <c>runonce</c> starts at 0.
	/// </summary>
	internal void Assign()
	{
		foreach ( var (name, value) in Decl.Properties )
		{
			bool declared = Decl.Declared.TryGetValue( name, out int parts );
			if ( !variables.TryGetValue( name, out var variable ) )
				variables[name] = variable = Make( name, parts );
			if ( !declared )
				variable.Assign( value, Gui, this );
		}
		foreach ( var child in Children )
			child.Assign();
	}

	/// <summary>A variable of this window by name, made (as a number, or text for those that are) if it isn't there.</summary>
	public GuiVariable Get( string name, bool make = false )
	{
		if ( variables.TryGetValue( name, out var variable ) )
			return variable;
		return make ? variables[name] = Make( name, 0 ) : null;
	}

	public float Time => Gui.Time;

	public float Read( GuiRef variable, int part ) => Gui.Find( this, variable ) is { } found ? found.Read( Gui, part ) : Gui.ReadState( variable, part );

	public IEnumerable<GuiWindow> All => Children.SelectMany( x => x.All ).Prepend( this );

	/// <summary>
	/// Runs it at the GUI's time, as Doom3.exe's window Time does: at most every 16 ms, first what's bound to
	/// expressions, then <c>onEvent</c>, transitions, the timeline, and then the windows inside it.
	/// </summary>
	internal bool WouldTick( float time ) => time - lastTime >= 16;

	/// <returns>Whether it ran (it may have changed).</returns>
	public bool Tick( float time )
	{
		if ( time - lastTime < 16 )
			return false;
		lastTime = time;

		foreach ( var variable in variables.Values )
		{
			if ( variable.IsDynamic )
				variable.Update( Gui, this, time );
		}
		if ( Decl.Events.TryGetValue( "onevent", out var everyFrame ) )
			Run( everyFrame );
		RunTimeline( time );
		foreach ( var child in Children )
			child.Tick( time );
		return true;
	}

	/// <summary>
	/// From 0x5447f0: the timeline starts at the GUI's time when it's first run. Each <c>onTime</c> that's due and
	/// hasn't run since the last reset runs, all those that are due at once, in order. Nothing runs while
	/// <c>notime</c> is set.
	/// </summary>
	void RunTimeline( float time )
	{
		if ( NoTime[0] != 0 || pending.Length == 0 )
			return;
		if ( timelineStart < 0 )
			timelineStart = time;
		for ( int i = 0; i < pending.Length; i++ )
		{
			if ( !pending[i] || time - timelineStart < Decl.Timeline[i].Time )
				continue;
			pending[i] = false;
			Run( Decl.Timeline[i].Script );
		}
	}

	/// <summary>From 0x542030: the timeline starts again from <paramref name="at"/> milliseconds in, and <c>notime</c> is cleared.</summary>
	public void ResetTime( float at )
	{
		timelineStart = Gui.Time - at;
		for ( int i = 0; i < pending.Length; i++ )
		{
			if ( Decl.Timeline[i].Time >= at )
				pending[i] = true;
		}
		NoTime.Set( "0", Gui, this );
	}

	/// <summary>Whether it's shown and takes events (<c>visible</c> and not <c>noevents</c>).</summary>
	bool TakesEvents => Visible[0] != 0 && (Get( "noevents" )?[0] ?? 0) == 0;

	/// <summary>
	/// How far its children are moved in by its border, as <see cref="GuiPanel"/> draws them (from 0x5419d0, with a
	/// border that's drawn).
	/// </summary>
	float Inset => Get( "bordersize" ) is { } border && border[0] > 0 && BorderColor[3] > 0 ? border[0] : 0;

	bool? isSimple;

	/// <summary>
	/// Whether the game makes it a simple window, which is only drawn and never hears of the cursor or clicks
	/// (idWindow::IsSimple, Doom3.exe 0x542ff0): it has no windows inside it, none of the eleven event scripts, no
	/// <c>onTime</c>, and no expressions to work out. Two flags it also checks (0x180) aren't set by anything in a file.
	/// Not checked: whether <c>onNamedEvent</c> counts (here a window with one isn't simple), and which values count as
	/// expressions (here anything but a constant or one variable).
	/// </summary>
	internal bool IsSimple => isSimple ??= Children.Count == 0 && Decl.Events.Count == 0 && Decl.NamedEvents.Count == 0
		&& Decl.Timeline.Count == 0 && !Decl.Properties.Any( x => x.Value.Parts.Any( p => p is not (GuiExpression.Constant or GuiExpression.Variable) ) );

	/// <summary>Where its rect is on the GUI's 640 by 480: its own rect moved by its parents' client rects.</summary>
	public Rect ScreenRect
	{
		get
		{
			float x = RectVar[0], y = RectVar[1];
			for ( var parent = Parent; parent is not null; parent = parent.Parent )
			{
				float inset = parent.Inset;
				x += parent.RectVar[0] + inset;
				y += parent.RectVar[1] + inset;
			}
			return new Rect( x, y, RectVar[2], RectVar[3] );
		}
	}

	/// <summary>
	/// Whether a point of the GUI is on its rect, as idRectangle's Contains (0x5385c0): edges included, nothing for a
	/// rect of no size, and nothing for a negative width or height (mirrored windows never take the cursor).
	/// </summary>
	public bool Contains( float x, float y )
	{
		var rect = ScreenRect;
		if ( rect.Width == 0 && rect.Height == 0 )
			return false;
		return x >= rect.Left && rect.Left + rect.Width >= x && y >= rect.Top && rect.Top + rect.Height >= y;
	}

	/// <summary>The child that the cursor was last over (the game's overChild).</summary>
	GuiWindow over;

	/// <summary>
	/// Whether the cursor is the hand while it's on this window: PostParse (Doom3.exe 0x541c40) sets the window's cursor
	/// byte (0xd2) to the hand for a window with <c>onAction</c>. Nothing else in Doom3.exe writes that byte (the
	/// constructor clears it, savegames keep it), and no <c>cursor</c> key is read from a file.
	/// </summary>
	bool ShowsHand => Decl.Events.ContainsKey( "onaction" );

	/// <summary>
	/// Whether the cursor is the hand with the cursor at a point, from RouteMouseCoords (0x548060): the topmost child that's
	/// shown, takes events and has the point gives the GUI its cursor (0x54822c, before it's entered or exited), then the
	/// same happens in that child, so the deepest such window decides; with none, the arrow (each event starts with it,
	/// 0x54f5b4). The game gets that deep one level a move, and moves the cursor every frame a GUI is focused; this goes
	/// straight down and changes nothing, so each player's own cursor can be drawn from it.
	/// </summary>
	internal bool HandAt( float x, float y )
	{
		bool hand = false;
		for ( var window = this; window is not null; )
		{
			GuiWindow next = null;
			for ( int i = window.Children.Count - 1; i >= 0; i-- )
			{
				var child = window.Children[i];
				if ( child.IsSimple || !child.TakesEvents || !child.Contains( x, y ) )
					continue;
				next = child;
				hand = child.ShowsHand;
				break;
			}
			window = next;
		}
		return hand;
	}

	/// <summary>
	/// The cursor moved, from RouteMouseCoords (Doom3.exe 0x548060). The topmost child that's shown, takes events and has
	/// the cursor is the one; if it isn't the child the cursor was over, that one's <c>onMouseExit</c> runs and
	/// this one's <c>onMouseEnter</c>, and that's all for this move (the windows inside it hear of the cursor on the next
	/// move); if it is, the move goes on into it. With no such child, the one it was over has <c>onMouseExit</c>. Which
	/// cursor that shows is <see cref="HandAt"/>.
	/// </summary>
	internal void RouteMouse( float x, float y )
	{
		for ( int i = Children.Count - 1; i >= 0; i-- )
		{
			var child = Children[i];
			if ( child.IsSimple || !child.TakesEvents || !child.Contains( x, y ) )
				continue;
			if ( child != over )
			{
				over?.MouseExit();
				over = child;
				child.MouseEnter();
				return;
			}
			child.RouteMouse( x, y );
			return;
		}
		if ( over is not null )
		{
			over.MouseExit();
			over = null;
		}
	}

	/// <summary>From 0x5414d0 and 0x5414f0: the events run unless it's <c>noevents</c>.</summary>
	void MouseEnter()
	{
		if ( (Get( "noevents" )?[0] ?? 0) == 0 )
			RunEvent( "onmouseenter" );
	}

	void MouseExit()
	{
		if ( (Get( "noevents" )?[0] ?? 0) == 0 )
			RunEvent( "onmouseexit" );
	}

	/// <summary>
	/// The first mouse button went down or up, from window HandleEvent (0x54f520). The children that are shown, take events
	/// and have the cursor hear of it first, topmost first, and the windows in them before them; the first of all those
	/// windows with <c>onAction</c> (<c>onActionRelease</c> when it goes up) runs it, and no other does. Once a child's
	/// scripts have given the game a command, nothing else hears of it.
	/// </summary>
	/// <param name="ran">Whether a window has run its script already in this event.</param>
	internal void MouseButton( bool down, float x, float y, ref bool ran )
	{
		if ( !TakesEvents )
			return;
		for ( int i = Children.Count - 1; i >= 0; i-- )
		{
			var child = Children[i];
			if ( child.IsSimple || !child.TakesEvents || !child.Contains( x, y ) )
				continue;
			int before = Gui.CommandLength;
			child.MouseButton( down, x, y, ref ran );
			if ( Gui.CommandLength != before )
				return;
		}
		// A list takes the row under the cursor as its selection before its onAction runs (the PDA's lists read it in their
		// onAction through the game's updatepda).
		if ( down && !ran && IsList && Contains( x, y ) )
			SelectRowAt( y );
		if ( !ran && Decl.Events.TryGetValue( down ? "onaction" : "onactionrelease", out var script ) )
		{
			ran = true;
			Run( script );
		}
	}

	// ---- listDef: a list of rows the game gives through the GUI's state (the PDA's PDAs, emails, audio logs and videos).

	/// <summary>Whether it's a <c>listDef</c>.</summary>
	public bool IsList => Decl.Kind.Equals( "listDef", StringComparison.OrdinalIgnoreCase );

	/// <summary>The list's <c>listName</c>: its rows are the state's <c>&lt;listName&gt;_item_&lt;n&gt;</c> and its selection <c>&lt;listName&gt;_sel_0</c>.</summary>
	public string ListName => IsList ? Get( "listname" )?.ReadText( Gui ) ?? "" : "";

	/// <summary>
	/// How tall a row is in the GUI's units, set by whoever draws the list (it depends on the font), so that clicks find the
	/// row that's drawn under the cursor.
	/// </summary>
	public float ListRowHeight { get; set; } = 16;

	/// <summary>The most rows read (the PDA's lists are cleared up to 128 by the game).</summary>
	public const int MaxListRows = 128;

	/// <summary>The list's rows: its items from the state, up to the first that's missing or empty.</summary>
	public int ListCount()
	{
		var name = ListName;
		if ( name.Length == 0 )
			return 0;
		int count = 0;
		while ( count < MaxListRows && Gui.State.Get( $"{name}_item_{count}" ).Length > 0 )
			count++;
		return count;
	}

	public string ListItem( int row ) => Gui.State.Get( $"{ListName}_item_{row}" );

	/// <summary>The selected row, or -1.</summary>
	public int ListSelection => Lexer.TryParse( Gui.State.Get( $"{ListName}_sel_0" ), out float sel ) ? (int)sel : -1;

	/// <summary>Where its first row starts below its top, set with <see cref="ListRowHeight"/>.</summary>
	public float ListFirstRow { get; set; } = 5;

	void SelectRowAt( float y )
	{
		int row = (int)MathF.Floor( (y - ScreenRect.Top - ListFirstRow) / MathF.Max( ListRowHeight, 1 ) );
		if ( row < 0 || row >= ListCount() )
			return;
		Gui.State.Set( $"{ListName}_sel_0", row.ToString() );
	}

	/// <summary>Whether it or a window inside it has <c>onAction</c>, which is what makes a GUI interactive (0x543050).</summary>
	internal bool HasAction => Decl.Events.ContainsKey( "onaction" ) || Children.Any( x => x.HasAction );

	/// <summary>From 0x5443c0: <c>onActivate</c> or <c>onDeactivate</c> runs in it, then in the windows inside it.</summary>
	internal void Activate( bool active )
	{
		RunEvent( active ? "onactivate" : "ondeactivate" );
		foreach ( var child in Children )
			child.Activate( active );
	}

	/// <summary>From 0x541510: <c>onTrigger</c> runs in it, then in the windows inside it.</summary>
	internal void Trigger()
	{
		RunEvent( "ontrigger" );
		foreach ( var child in Children )
			child.Trigger();
	}

	/// <summary>
	/// A word of a script's command as the game reads it: a variable's value when it names one (<c>gui::gui_parm5</c>,
	/// <c>$name</c>), otherwise the word itself.
	/// </summary>
	string Resolve( string word )
	{
		if ( string.IsNullOrEmpty( word ) || !word.StartsWith( '$' ) && !word.StartsWith( "gui::", StringComparison.OrdinalIgnoreCase ) )
			return word ?? "";
		var name = GuiRef.Parse( word );
		if ( name.IsState )
			return Gui.State.Get( name.Name );
		return Gui.Find( this, name )?.ReadText( Gui ) ?? word;
	}

	/// <summary>Runs one of its events, if it has it (<c>onaction</c>, <c>onmouseenter</c> …).</summary>
	public bool RunEvent( string name )
	{
		if ( !Decl.Events.TryGetValue( name, out var script ) )
			return false;
		Run( script );
		return true;
	}

	public bool RunNamedEvent( string name )
	{
		bool ran = false;
		if ( Decl.NamedEvents.TryGetValue( name.ToLowerInvariant(), out var script ) )
		{
			Run( script );
			ran = true;
		}
		foreach ( var child in Children )
			ran |= child.RunNamedEvent( name );
		return ran;
	}

	public void Run( GuiCommand[] script )
	{
		foreach ( var command in script )
		{
			switch ( command )
			{
				// From the set command (0x5338e0): setting cmd gives the game a command, made of the value's words.
				case GuiCommand.Set set when !set.Target.IsState && set.Target.Name == "cmd":
					Gui.AddCommand( string.Join( ' ', set.Parts.Select( Resolve ) ) );
					break;
				case GuiCommand.Set set:
					Gui.Set( this, set.Target, set.Value );
					break;
				// From 0x533b70: runScript gives the game "runScript" and its argument's value.
				case GuiCommand.Other { Name: "runscript" } run:
					Gui.AddCommand( "runScript " + Resolve( run.Arguments.FirstOrDefault() ) );
					break;
				// From 0x5331f0: showCursor turns the desktop's nocursor flag off or on.
				case GuiCommand.Other { Name: "showcursor" } show:
					Gui.NoCursor = !(Lexer.TryParse( Resolve( show.Arguments.FirstOrDefault() ), out float on ) && (int)on != 0);
					break;
				case GuiCommand.Transition transition:
					if ( Gui.Find( this, transition.Target, make: true ) is { } variable )
						variable.StartTransition( transition.From, transition.To, Gui.Time, transition.Duration, transition.Accel, transition.Decel, Gui, this );
					break;
				case GuiCommand.ResetTime reset:
					var target = reset.Window is null ? this : Gui.FindWindow( reset.Window );
					target?.ResetTime( reset.Time );
					break;
				case GuiCommand.If branch:
					Run( branch.Condition.Evaluate( this ) != 0 ? branch.Then : branch.Else );
					break;
				case GuiCommand.Other other:
					Gui.OnCommand?.Invoke( this, other );
					break;
			}
		}
	}

	public override string ToString() => $"{Decl.Kind} {Name}";
}
