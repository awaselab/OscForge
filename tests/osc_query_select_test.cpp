#include <assert.h>
#include <stddef.h>

#include "OscQuerySelect.h"

int main() {
  const char* names[] = {"receiver-a", "receiver-b", "receiver-c"};

  int resolveCalls = 0;
  const int defaultTarget = oscforge::selectOscQueryService(
      "", 3U, [&names](size_t index) { return names[index]; },
      [&resolveCalls](size_t index) {
        ++resolveCalls;
        return index == 1U;
      });
  assert(defaultTarget == 1);
  assert(resolveCalls == 2);

  resolveCalls = 0;
  const int namedTarget = oscforge::selectOscQueryService(
      "receiver-b", 3U, [&names](size_t index) { return names[index]; },
      [&resolveCalls](size_t) {
        ++resolveCalls;
        return true;
      });
  assert(namedTarget == 1);
  assert(resolveCalls == 1);

  resolveCalls = 0;
  const int missingTarget = oscforge::selectOscQueryService(
      "Receiver-b", 3U, [&names](size_t index) { return names[index]; },
      [&resolveCalls](size_t) {
        ++resolveCalls;
        return true;
      });
  assert(missingTarget == -1);
  assert(resolveCalls == 0);

  resolveCalls = 0;
  const int incompatibleTarget = oscforge::selectOscQueryService(
      "receiver-b", 3U, [&names](size_t index) { return names[index]; },
      [&resolveCalls](size_t) {
        ++resolveCalls;
        return false;
      });
  assert(incompatibleTarget == -1);
  assert(resolveCalls == 1);
}
