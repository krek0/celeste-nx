#pragma once
#include <stdbool.h>

enum { PACKS_MAX = 64, PACK_NAME_MAX = 96 };

// Scans sdmc:/switch/celeste-nx/Profiles. If absent or empty, PacksCount() is 0.
void PacksScan(void);
int PacksCount(void);
int PacksSelected(void);
bool PacksNeedsChoice(void);
const char *PacksName(int index);
const char *PacksLabel(int index);

// Applies the chosen profile: writes profile.txt, sets CELESTE_NX_PROFILE, and points
// boot-list.txt and loading-times.txt to the profile's own cache folder.
void PacksSelect(int index);
