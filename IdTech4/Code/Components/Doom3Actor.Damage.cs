using IdTech4.Actors;
using IdTech4.Formats;
using IdTech4.Scripting;
using Sandbox.Npcs.Layers;

namespace IdTech4;

// What hits and death do to an actor, on the host (idActor's Damage 0x100127f0 and Pain 0x10012a10, idAI's Pain 0x100be570
// and Killed 0x100bc640 in base gamex86.dll).
public sealed partial class Doom3Actor
{
	/// <summary>The damage zone of each joint that's in one, and what a hit there is multiplied by (0x10014ca0).</summary>
	readonly Dictionary<string, (string Zone, float Scale)> zones = new( StringComparer.OrdinalIgnoreCase );

	/// <summary>Whether its script has changed what those are multiplied by, which a save then has to keep.</summary>
	bool scalesChanged;

	/// <summary>
	/// What no hit takes its health below, or -1 for none (<c>setDamageCap</c>, d3xp 0x10010e50): a boss' script has it come
	/// to its next phase by that, however hard it's hit.
	/// </summary>
	int damageCap = -1;

	/// <summary>How much of the hit being dealt the cap held off. It's felt all the same.</summary>
	int heldOff;

	/// <summary>Its health, which goes below 0 where the NPC's doesn't.</summary>
	int health;
	int painThreshold, painDelay, painDebounce;
	bool takesDamage = true;

	/// <summary>Whether it can be hurt, on the host.</summary>
	internal bool TakesDamage => takesDamage;

	/// <summary>Whether its entityDef has a ragdoll (<c>ragdoll</c> names its articulated figure).</summary>
	internal bool HasRagdoll => !string.IsNullOrEmpty( Key( "ragdoll" ) );

	void SetUpDamage()
	{
		health = Monster is { } npc ? (int)npc.Health : 0;
		takesDamage = Whole( "noDamage" ) == 0;
		painThreshold = Whole( "pain_threshold" );
		painDelay = (int)(Number( "pain_delay" ) * 1000);
		const string zoneKey = "damage_zone ";
		foreach ( var key in Doom3EntityEvents.KeysOf( Entity ).Where( x => x.StartsWith( zoneKey, StringComparison.OrdinalIgnoreCase ) ).ToArray() )
		{
			var zone = key[zoneKey.Length..].Trim();
			float scale = Number( $"damage_scale {zone}", 1 );
			foreach ( int joint in JointList.Read( Key( key ) ?? "", bodyModel.Mesh.Joints ) )
				zones[bodyModel.Mesh.Joints[joint].Name] = (zone, scale);
		}
	}

	/// <summary>
	/// What hits on a zone's joints are multiplied by from now on (d3xp 0x10014c30), or on every joint, in a zone or not
	/// (0x10014c90).
	/// </summary>
	void ScaleZone( string zone, float scale )
	{
		scalesChanged = true;
		foreach ( var joint in bodyModel.Mesh.Joints )
		{
			var had = zones.GetValueOrDefault( joint.Name, ("", 1) );
			if ( zone is null || had.Zone.Equals( zone, StringComparison.OrdinalIgnoreCase ) )
				zones[joint.Name] = (had.Zone, scale);
		}
	}

	/// <summary>
	/// Where a hit was. The game goes by the joint of the mesh there, not by the figure's body: dhewm3 has a pistol's hit on
	/// a maintenance zombie's head at an eyelid's joint, and that head's body is on the neck, which is in no zone. A head
	/// that's a model of its own is hit through the body's figure, which has one for it. A bullet that a client reports comes
	/// without its hitbox, but with its bone. What has no figure is hit where the shot goes on to meet its mesh, else at
	/// the nearest point of that. Splash and the like have no joint, so no zone (dhewm3: the berserk hunter's scales of 0
	/// don't lessen what comes without one).
	/// </summary>
	(string Zone, float Scale) ZoneOf( in DamageInfo info )
	{
		var joint = info.Hitbox?.Bone?.Name;
		var bones = Renderer.Model.Bones.AllBones;
		if ( joint is null && info.ImpulseOnDeath is { } hit && hit.Bone >= 0 && hit.Bone < bones.Count )
			joint = bones[hit.Bone].Name;
		bool isAimed = info.ImpulseOnDeath is not null || info.Tags.Has( "projectile" ) || info.Tags.Has( "melee" ) && Doom3Entity.PlayerOf( info.Attacker ).IsValid();
		if ( zones.Count == 0 || joint is null && !isAimed )
			return ("", 1);
		var direction = (info.Position - info.Origin).Normal;
		bool hasFigure = Renderer.Model.Physics is { Parts.Count: > 0 };
		if ( !hasFigure && !direction.IsNearZeroLength && bodyModel.JointAlong( Renderer, info.Position, direction ) is { } met )
			return zones.GetValueOrDefault( met, ("", 1) );
		bool isOwnHead = headModel is not null && joint is not null && zones.TryGetValue( joint, out var known ) && known.Zone.Equals( "head", StringComparison.OrdinalIgnoreCase );
		if ( !isOwnHead )
			joint = bodyModel.JointAt( Renderer, info.Position, joint ) ?? joint;
		return joint is not null && zones.TryGetValue( joint, out var zone ) ? zone : ("", 1);
	}

	/// <summary>
	/// What a hit takes: whole points, times its zone's scale and rounded up; nothing while it takes no damage, and from a
	/// final boss only by what's made for it.
	/// </summary>
	internal void Damaging( Component.IDamageable.DamageEvent e )
	{
		if ( !SetUpHost() )
			return;
		heldOff = 0;
		if ( !takesDamage || IsDead || Whole( "finalBoss" ) != 0 && !HurtsBoss( e.DamageInfo ) || IsOwnAsteroid( e.DamageInfo ) )
		{
			e.Cancelled = true;
			return;
		}
		// Sandbox doubles what hits any NPC's head, after this. Here a zone's own scale says what a hit there does.
		e.DamageInfo.Tags.Remove( "head" );
		int amount = (int)e.AcceptedDamage;
		var (_, scale) = ZoneOf( e.DamageInfo );
		if ( scale != 1 )
			amount = (int)MathF.Ceiling( amount * scale );
		// 0x100b3450: what it launched itself hurts it half as much.
		if ( e.Instigator == GameObject && Doom3Damage.Projectile is not null )
			amount = (amount + 1) / 2;
		if ( amount <= 0 )
			e.Cancelled = true;
		// 0x100155e8 in d3xp
		if ( damageCap >= 0 && health - amount < damageCap )
		{
			int taken = Math.Max( health - damageCap, 0 );
			(heldOff, amount) = (amount - taken, taken);
		}
		e.AcceptedDamage = amount;
	}

	/// <summary>The Maledict isn't hurt by the asteroids it has fall (d3xp 0x1001546b).</summary>
	bool IsOwnAsteroid( in DamageInfo info ) => Doom3Damage.Of( info )?.Name?.ToLowerInvariant() is "damage_maledict_asteroid" or "damage_maledict_asteroid_splash"
		&& "monster_boss_d3xp_maledict".Equals( Key( "classname" ), StringComparison.OrdinalIgnoreCase );

	internal void Damaged( Component.IDamageable.DamageEvent e )
	{
		if ( script is null )
			return;
		int felt = (int)e.AcceptedDamage + heldOff;
		health -= (int)e.AcceptedDamage;
		if ( health <= 0 )
		{
			health = Math.Max( health, -999 );
			return;
		}
		script.Now = Scripts.EventTime;
		if ( !script.Started )
			Construct();
		bool hurts = Pain( felt, ZoneOf( e.DamageInfo ).Zone );
		SetFlag( painField, hurts );
		SetFlag( "AI_DAMAGE", true );
		nextBlink = script.Now;
		// Whoever did it becomes its enemy, if it's on another side.
		var attacker = e.Instigator;
		if ( attacker.IsValid() && attacker != GameObject )
		{
			SetFlag( specialDamageField, IsSpecial( e.DamageInfo ) );
			if ( Doom3Actors.Get( Scene )?.EntityOf( attacker ) is { } by && by != enemy && IsHostileTo( by ) )
			{
				// 0x100be671: that gives them away to everybody.
				Doom3Actors.Get( Scene ).Alert( by );
				SetEnemy( by );
			}
		}
		Publish();
	}

	/// <summary>The <c>special_damage</c> of the projectile that hit it (0x100be5ca), the only kind that some bosses flinch at.</summary>
	bool IsSpecial( in DamageInfo info )
	{
		if ( info.Tags.Has( Doom3SoulCube.DamageTag ) )
			return true;
		var decls = Entity.Game?.Decls;
		return Doom3Damage.Projectile is { } name && decls?.Entities.GetValueOrDefault( name.ToLowerInvariant() ) is { } def
			&& Doom3EntityEvents.LeadingNumber( decls.ValueOf( def, "special_damage" ), true ) != 0;
	}

	/// <summary>
	/// What hurts a final boss: the soul cube, or in RoE the one projectile that its dll names (d3xp 0x100153b3). Anything does
	/// with no Doom 3 map there, where nobody can be expected to have those.
	/// </summary>
	bool HurtsBoss( in DamageInfo info ) => Scripts is not { HasWorld: true } || (Entity.Mount == "d3xp"
		? "projectile_helltime_killer".Equals( Doom3Damage.Projectile, StringComparison.OrdinalIgnoreCase )
		: info.Tags.Has( Doom3SoulCube.DamageTag ));

	/// <summary>
	/// It cries out, at most once in <c>pain_delay</c>, by the health it has left; and flinches, unless its script or its
	/// threshold forbid it. Which animation goes by where it was hit. Gives whether it flinches.
	/// </summary>
	bool Pain( int amount, string zone )
	{
		int now = script.Now;
		if ( now < painDebounce )
			return false;
		painDebounce = now + painDelay;
		PlaySound( health > 75 ? "snd_pain_small" : health > 50 ? "snd_pain_medium" : health > 25 ? "snd_pain_large" : "snd_pain_huge", 1 );
		if ( !script.AllowPain || now < script.NoPainUntil || painThreshold != 0 && amount < painThreshold )
			return false;
		var prefix = script.Prefix;
		script.PainAnimation = "";
		bool isZone = zone.Length > 0 && !zone.Equals( "legs", StringComparison.OrdinalIgnoreCase );
		if ( isZone && prefix.Length > 0 && bodyAnimator.Has( $"{prefix}_pain_{zone}" ) )
			script.PainAnimation = $"{prefix}_pain_{zone}";
		else if ( isZone && bodyAnimator.Has( $"pain_{zone}" ) )
			script.PainAnimation = $"pain_{zone}";
		else if ( prefix.Length > 0 && bodyAnimator.Has( $"{prefix}_pain" ) )
			script.PainAnimation = $"{prefix}_pain";
		return true;
	}

	/// <summary>
	/// Killed: it falls silent, its targets are activated by its killer, it lets go of what it's bound to, and its script's
	/// next state is <c>state_Killed</c>, whose animations' end tells it when to burn away. It drops what it carried. One
	/// that's blown apart in the game (<c>gib</c>) falls down like any other.
	/// </summary>
	internal void Killed( Component.IDamageable.DeathEvent e )
	{
		if ( !SetUpHost() || IsDead )
			return;
		int now = script.Now = Scripts.EventTime;
		if ( !script.Started )
			Construct();
		health = Math.Min( health, 0 );
		SetFlag( specialDamageField, IsSpecial( e.DamageInfo ) );
		// 0x100bc844
		if ( e.Instigator.IsValid() && e.Instigator != GameObject && Doom3Actors.Get( Scene )?.EntityOf( e.Instigator ) is { } killer )
			Doom3Actors.Get( Scene ).Alert( killer );
		if ( IsDormant )
			IsDormant = false;
		var sounds = Entity.Components.Get<Doom3SoundEmitter>();
		sounds?.Stop( 1 );
		sounds?.Stop( AmbientChannel );
		headAnimator?.ClearAll( now, 100 );
		moveType = MoveType.Dead;
		Entity.ActivateTargets( e.Instigator );
		StopMove( MoveStatus.Done );
		ClearEnemy();
		IsDead = true;
		HeldAt = null;
		EndTouchAttack();
		RemoveAttachments();
		Drop();
		SetFlag( "AI_DEAD", true );
		takesDamage = false;
		if ( Entity.IsBound )
			Entity.Unbind();
		bool bursts = !string.IsNullOrEmpty( Key( "model_death" ) );
		if ( HasRagdoll || bursts )
			PlaySound( "snd_death", 1 );
		if ( bursts )
		{
			Doom3ShaderParms.For( Entity )?.SetParm( 4, -now * 0.001f );
			Velocity = Vector3.Zero;
		}
		// Whatever it waited for won't come, and one that had stopped thinking does again.
		stopped = false;
		script.SetState( "state_Killed" );
		script.WaitsFor = "";
		Publish();
	}

	/// <summary>How long what it drops lies there, in seconds (0x1004c74b).</summary>
	const float DropLifetime = 300;

	/// <summary>
	/// What it leaves behind as it dies: each <c>def_dropDeathItem*</c> where its <c>dropDeathItem*Joint</c> is, turned and
	/// moved from there by its <c>…Rotation</c> and <c>…Offset</c>, after which its skin doesn't show it any more
	/// (<c>skin_dropDeath</c>; 0x1004ca20, as its ragdoll starts), and each <c>def_drops*</c> where it stands (0x100bc960).
	/// </summary>
	void Drop()
	{
		const string dropped = "def_drops", item = "def_dropDeathItem";
		foreach ( var key in Doom3EntityEvents.KeysOf( Entity ).Where( x => x.StartsWith( "def_drop", StringComparison.OrdinalIgnoreCase ) ).ToArray() )
		{
			if ( Key( key ) is not { Length: > 0 } what )
				continue;
			if ( key.StartsWith( dropped, StringComparison.OrdinalIgnoreCase ) )
				DropItem( what, new Transform( WorldPosition ) );
			else if ( key.StartsWith( item, StringComparison.OrdinalIgnoreCase ) )
			{
				var name = key["def_".Length..];
				if ( !TryGetJoint( Key( $"{name}Joint" ) ?? "", out var joint ) )
					joint = new Transform( Bounds.Center, WorldRotation );
				var turned = Doom3EntityEvents.Vector( Key( $"{name}Rotation" ) );
				DropItem( what, new Transform( joint.Position + Doom3EntityEvents.Vector( Key( $"{name}Offset" ) ), joint.Rotation * Rotation.From( turned.x, turned.y, turned.z ) ) );
			}
		}
		if ( Key( "skin_dropDeath" ) is { Length: > 0 } skin )
			SetSkin( skin );
	}

	/// <summary>
	/// An entity like any other that's made as the game runs, so a level change and a save treat it as the map's. A weapon is
	/// the mount's prefab of it (see <see cref="MapBuilder"/>), which is one no longer once somebody has it: then nothing
	/// removes it any more.
	/// </summary>
	void DropItem( string className, Transform at )
	{
		var angles = at.Rotation.Angles();
		var made = Doom3Spawner.Get( Scene )?.SpawnKeys( Entity, new()
		{
			["classname"] = className, ["dropped"] = "1", ["nodrop"] = "1",
			["origin"] = FormattableString.Invariant( $"{at.Position.x} {at.Position.y} {at.Position.z}" ),
			["angles"] = FormattableString.Invariant( $"{angles.pitch} {angles.yaw} {angles.roll}" ),
		}, Entity.Game );
		if ( made.IsValid() )
			Scripts.Post( made, DropLifetime, Doom3PostedEvents.ImmediateRemove );
	}

	/// <summary>The posted <c>kill</c> (0x100c2460): it dies by nobody's hand.</summary>
	internal void Kill()
	{
		if ( !SetUpHost() || IsDead || Monster is not { } npc )
			return;
		health = 0;
		npc.Health = 0;
	}

	/// <summary>Whether a grabber took it and hasn't let go yet, on the host: until then its script does nothing about its death.</summary>
	bool isGrabbed;

	/// <summary>
	/// Whether Resurrection of Evil's grabber takes it: only a living one that thinks, whose class after its first eight
	/// letters is one of these (d3xp 0x1004bd20), without the <c>noGrab</c> key.
	/// </summary>
	internal bool CanBeGrabbed
	{
		get
		{
			const int prefix = 8;
			if ( IsDead || IsDormant || Whole( "noGrab" ) != 0 || Key( "classname" ) is not { Length: > prefix } name )
				return false;
			var kind = name.AsSpan( prefix );
			const StringComparison any = StringComparison.OrdinalIgnoreCase;
			return kind.StartsWith( "flying_lostsoul", any ) || kind.StartsWith( "demon_trite", any )
				|| kind.Equals( "flying_forgotten", any ) || kind.Equals( "demon_cherub", any ) || kind.Equals( "demon_tick", any );
		}
	}

	/// <summary>A grabber takes it, on the host: it dies by its holder's hand. Gives whether it did (see <see cref="Doom3Weapon"/>'s remarks).</summary>
	internal bool Grab( GameObject by, GameObject weapon )
	{
		if ( !SetUpHost() || Monster is not { } npc )
			return false;
		const float suicide = 9999;
		using ( Doom3Damage.Using( Entity.Game.FindDamage( "damage_suicide" ) ) )
			((Component.IDamageable)npc).OnDamage( new DamageInfo( suicide, by, weapon ) { Position = WorldPosition } );
		return isGrabbed = IsDead;
	}

	/// <summary>The grabber lets it go, on the host.</summary>
	internal void LetGo() => isGrabbed = false;

	/// <summary>Whether it's dead without a ragdoll: it stays as it was, and nothing touches it any more.</summary>
	[Sync( SyncFlags.FromHost ), Change( nameof( ApplyStill ) )] internal bool IsStill { get; private set; }

	/// <summary>On the host, as it dies without a ragdoll.</summary>
	internal void LieDead()
	{
		IsStill = true;
		ApplyStill();
	}

	/// <summary>It died or came back to life, on the machines that are told.</summary>
	void ApplyLife( bool before, bool now )
	{
		if ( now )
			RemoveAttachments();
		else if ( before )
			StandUp();
	}

	/// <summary>Whether what it left as it died isn't there any more: it waits, unseen, to be brought back to life.</summary>
	bool isBodiless;

	/// <summary>Has its ragdoll go (0x100bf0f0), and with it what would clear the body away after a while.</summary>
	void StopRagdoll()
	{
		if ( !IsDead )
			return;
		isBodiless = true;
		foreach ( var physics in Components.GetAll<ModelPhysics>( FindMode.EverythingInSelf ).ToArray() )
		{
			physics.Destroy();
			Network.Refresh( physics );
		}
	}

	/// <summary>
	/// Makes a dead one an NPC again, as it was built: the engine's own is over with its death. An archvile has the monsters
	/// that it brings back do this themselves (<c>state_Resurrect</c>). On the host.
	/// </summary>
	void Revive()
	{
		StopRagdoll();
		isBodiless = IsStill = IsDead = false;
		Velocity = Vector3.Zero;
		StandUp();
		string Value( string key ) => Key( key );
		if ( GameObject.Children.FirstOrDefault( x => x.Name == "collider" ) is { } hull )
		{
			Hull = MapBuilder.AddHull( hull, Value );
			Network.Refresh( Hull );
		}
		if ( Components.Get<ModelHitboxes>( FindMode.EverythingInSelf ) is null )
		{
			var hitboxes = AddComponent<ModelHitboxes>();
			(hitboxes.Renderer, hitboxes.Target) = (Renderer, GameObject);
			Network.Refresh( hitboxes );
		}
		var npc = MapBuilder.AddNpc( Renderer, Key( "classname" ), Value );
		// The clients' NPC takes the layers that are there before it.
		foreach ( var layer in Components.GetAll<BaseNpcLayer>( FindMode.EverythingInSelf ).ToArray() )
			Network.Refresh( layer );
		Network.Refresh( npc );
		Network.Refresh( this );
		ApplySolid();
	}

	/// <summary>Its body is an actor's again, on every machine.</summary>
	void StandUp()
	{
		GameObject.Tags.Remove( "ragdoll" );
		GameObject.Tags.Remove( "removable" );
		GameObject.Tags.Add( "npc" );
		if ( Renderer.IsValid() )
		{
			Renderer.ClearPhysicsBones();
			Renderer.UseAnimGraph = true;
		}
		HiddenChanged();
		Scripts?.Animate( this );
	}

	/// <summary>
	/// What the engine does to an NPC that becomes a ragdoll, on every machine. With a <c>model_death</c> that's what is seen
	/// of it from now on, as of a lost soul, which bursts.
	/// </summary>
	void ApplyStill()
	{
		if ( !IsStill )
			return;
		if ( Key( "model_death" ) is { Length: > 0 } remains && Renderer.IsValid() && Components.Get<Doom3Particles>() is null )
		{
			Renderer.Enabled = false;
			var particles = AddComponent<Doom3Particles>();
			(particles.Mount, particles.Particle, particles.Offset) = (Entity.Mount, remains, Doom3EntityEvents.Vector( Key( "offsetModel" ) ));
		}
		foreach ( var collider in Components.GetAll<Collider>( FindMode.EverythingInSelfAndDescendants ).ToArray() )
			collider.Destroy();
		Components.Get<ModelHitboxes>( FindMode.EverythingInSelf )?.Destroy();
		GameObject.Tags.Remove( "npc" );
		if ( !Doom3EntitySync.IsAuthority )
			Monster?.Destroy();
	}
}
