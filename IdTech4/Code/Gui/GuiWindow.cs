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

	/// <summary>Runs one of its events, if it has it (<c>onaction</c>, <c>onmouseenter</c> …). Nothing calls this yet but scripts' own.</summary>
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
				case GuiCommand.Set set:
					Gui.Set( this, set.Target, set.Value );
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
