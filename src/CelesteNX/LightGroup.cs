using Celeste;
using Microsoft.Xna.Framework;
using Monocle;

namespace CelesteNX;

/// <summary>
/// One check for all the light blockers of an entity made of many tiles. The game gives each 8x8
/// tile its own LightOcclude, which compares its rectangle with the previous one at every step. They
/// have fixed offsets, so none can change unless the entity moves or is shown or hidden.
/// </summary>
internal sealed class LightGroup : Component {
    public const int Minimum = 8;
    private readonly LightOcclude[] members;
    private Vector2 position;
    private bool visible, known;
    private int next;

    private LightGroup(LightOcclude[] members) : base(true, false) => this.members = members;

    public static void Attach(Entity entity) {
        int count = 0;
        foreach (Component component in entity.Components) {
            if (component is LightGroup) return;
            if (Eligible(component)) count++;
        }
        if (count < Minimum) return;
        var members = new LightOcclude[count];
        int index = 0;
        foreach (Component component in entity.Components) if (Eligible(component)) members[index++] = (LightOcclude) component;
        foreach (LightOcclude member in members) member.Active = false;
        var group = new LightGroup(members);
        entity.Add(group);
        if (group.Entity == entity) group.MoveToEnd();
    }

    // At the end of the list, the game's loops can leave the light blockers out: this group updates
    // them, and LightOcclude draws nothing. The order of all other components is unchanged.
    private void MoveToEnd() {
        List<Component> all = Rooms.All(Entity.Components);
        var moved = new HashSet<Component>(members, ReferenceEqualityComparer.Instance);
        if (all.RemoveAll(moved.Contains) != members.Length) throw new InvalidOperationException("Light blockers changed while grouping them");
        all.AddRange(members);
        Entity.Components.InertTail = Rooms.Lists ? members : null;
    }

    private static bool Eligible(Component component) =>
        component.Active && component.GetType() == typeof(LightOcclude) && Rooms.Bounds((LightOcclude) component).HasValue;

    public override void Update() {
        if (Rooms.Lists != (Entity.Components.InertTail != null)) Entity.Components.InertTail = Rooms.Lists ? members : null;
        if (Rooms.Lights && known && Entity.Position == position && Entity.Visible == visible) {
            // Also notices, a little later, a single tile that a mod fades or hides on its own.
            if (++next >= members.Length) next = 0;
            Refresh(members[next]);
            return;
        }
        position = Entity.Position; visible = Entity.Visible; known = true;
        foreach (LightOcclude member in members) Refresh(member);
    }

    private void Refresh(LightOcclude member) { if (member.Entity == Entity) member.Update(); }
}
