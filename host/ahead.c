// A large room holds far more objects than the processor cache, so the game waits for the memory of each one in turn.
// The game says here where it is in its list, and the objects a little further are asked for ahead of time, one step of the way
// (entity, its components, each of them) at a time: when the game gets there, they have arrived. PRFM never waits, never fails and
// changes nothing. Called from .NET with SuppressGCTransition: objects cannot move until this returns, so it must stay short.
#include <stdint.h>

typedef const char *Object; // 0: its type, then its fields. Of an array: type, length, elements.
enum { Line = 64, Group = 8 };

// Where the fields are: found once by comparing with known values, see CelesteFindField.
static struct { int components, collider, updating, rendering, list, entity, own_collider; } at;

static inline void Near(const char *p) { __builtin_prefetch(p, 0, 3); } // PLDL1KEEP
static inline Object Field(Object o, int where) { return *(Object const *)(o + where); }
// MethodTable::m_BaseSize. The collector marks an object in the low bits of its type.
static inline unsigned Size(Object o) { return *(const uint32_t *)((*(uintptr_t const *)o & ~(uintptr_t)7) + 4); }

static inline void Rest(Object o, unsigned from, unsigned most) {
    unsigned size = Size(o);
    if (size > most) size = most;
    for (; from < size; from += Line) Near(o + from);
}

/// Where in the first object is the reference to the second one, 0 if nowhere.
int CelesteFindField(Object const *pair) {
    Object o = pair[0], value = pair[1];
    if (!o || !value) return 0;
    for (unsigned i = 8, size = Size(o) - 8; i < size; i += 8) if (Field(o, i) == value) return i;
    return 0;
}

/// Returns 1 if ready.
int CelesteAheadFields(int components, int collider, int updating, int rendering, int list, int entity, int own_collider) {
    at.components = components; at.collider = collider; at.updating = updating; at.rendering = rendering;
    at.list = list; at.entity = entity; at.own_collider = own_collider;
    return components && collider && updating && rendering && list && entity && own_collider;
}

#define EACH(first) for (Object const *p = all + (first), *end = all + ((first) + Group < count ? (first) + Group : count); p < end; p++) if (*p)

static inline void Entities(Object const *all, int count, int i) { EACH(i) { Near(*p); Near(*p + Line); Near(*p + 2 * Line - 16); } }
static inline void Lists(Object const *all, int count, int i) {
    EACH(i) {
        Rest(*p, 2 * Line, 6 * Line);
        Object components = Field(*p, at.components);
        if (components) { Near(components); Near(components + Line); }
    }
}
static inline void Chosen(Object const *all, int count, int i, int chosen) {
    EACH(i) {
        Object components = Field(*p, at.components);
        if (!components) continue;
        Object list = Field(components, at.list), array = Field(components, chosen);
        if (list) Near(list);
        if (array) Near(array);
    }
}
static inline void Parts(Object const *all, int count, int i, int chosen, int most) {
    EACH(i) {
        Object components = Field(*p, at.components), array = components ? Field(components, chosen) : 0;
        if (!array) continue;
        int parts = *(const int32_t *)(array + 8);
        if (parts > most) parts = most;
        for (Object const *part = (Object const *)(array + 16), *last = part + parts; part < last; part++) if (*part) { Near(*part); Near(*part + Line); Near(*part + 2 * Line); }
    }
}

/// The entities are about to be updated from the one at this place on. Call it every 8 entities.
void CelesteAheadUpdate(Object const *all, int count, int place) {
    if (place == 0) {
        Entities(all, count, 0); Entities(all, count, Group); Entities(all, count, 2 * Group);
        Lists(all, count, 0); Lists(all, count, Group);
        Chosen(all, count, 0, at.updating);
    }
    Entities(all, count, place + 3 * Group);
    Lists(all, count, place + 2 * Group);
    Chosen(all, count, place + Group, at.updating);
    Parts(all, count, place, at.updating, 6);
}

/// All of them are about to be drawn, or most of them are about to be passed over.
void CelesteAheadRender(Object const *all, int count, int most) {
    enum { Step = 2 * Group };
    for (int i = 0; i < count + 3 * Step; i += Group) {
        if (i < count) Entities(all, count, i);
        if (!most) continue;
        if (i >= Step && i - Step < count) Lists(all, count, i - Step);
        if (i >= 2 * Step && i - 2 * Step < count) Chosen(all, count, i - 2 * Step, at.rendering);
        if (i >= 3 * Step) Parts(all, count, i - 3 * Step, at.rendering, 4);
    }
}

/// The colliders of these entities are about to be compared, from this place on. Call it every 8 entities.
void CelesteAheadColliders(Object const *all, int count, int place) {
    if (place == 0) { Entities(all, count, 0); Entities(all, count, Group); Entities(all, count, 2 * Group); EACH(0) { Object c = Field(*p, at.collider); if (c) { Near(c); } } }
    if (place + 3 * Group < count) Entities(all, count, place + 3 * Group);
    if (place + Group < count) EACH(place + Group) { Object c = Field(*p, at.collider); if (c) { Near(c); Near(c + 32); } }
}

/// The same for components which have a collider of their own, or the one of their entity.
void CelesteAheadParts(Object const *all, int count, int place) {
    if (place == 0) {
        Entities(all, count, 0); Entities(all, count, Group); Entities(all, count, 2 * Group);
        for (int i = 0; i <= Group; i += Group) if (i < count) EACH(i) { Object e = Field(*p, at.entity); if (e) { Near(e); Near(e + Line); } }
    }
    if (place + 3 * Group < count) Entities(all, count, place + 3 * Group);
    if (place + 2 * Group < count) EACH(place + 2 * Group) { Object e = Field(*p, at.entity); if (e) { Near(e); Near(e + Line); } }
    if (place + Group < count) EACH(place + Group) {
        Object e = Field(*p, at.entity), c = Field(*p, at.own_collider);
        if (!c && e) c = Field(e, at.collider);
        if (c) Near(c);
    }
}

/// Gives the functions above to the game. An older launcher does not have this one: the game then reads by itself.
int CelesteAhead(void **functions, int count) {
    void *all[] = { (void *)CelesteFindField, (void *)CelesteAheadFields, (void *)CelesteAheadUpdate, (void *)CelesteAheadRender, (void *)CelesteAheadColliders, (void *)CelesteAheadParts };
    enum { Known = sizeof(all) / sizeof(*all) };
    for (int i = 0; i < count && i < Known; i++) functions[i] = all[i];
    return Known;
}
