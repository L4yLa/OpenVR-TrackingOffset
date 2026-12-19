#pragma once

namespace oto {
class OffsetStore;

namespace hooks {
void Install(OffsetStore* store);

void Remove();

bool IsActive();

} // namespace hooks
} // namespace oto
