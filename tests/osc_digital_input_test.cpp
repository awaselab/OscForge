#include <assert.h>
#include <stdint.h>
#include <string.h>

#include "OscForgeDigitalInput.h"

struct FakeSender {
  bool wasInt = false;
  int32_t value = -1;
  const char* path = nullptr;

  bool send(const char* sentPath, bool sentValue) {
    path = sentPath;
    wasInt = false;
    value = sentValue;
    return true;
  }

  bool send(const char* sentPath, int32_t sentValue) {
    path = sentPath;
    wasInt = true;
    value = sentValue;
    return true;
  }
};

int main() {
  FakeSender sender;
  for (int type = 0; type < 2; ++type) {
    for (int value = 0; value < 2; ++value) {
      assert(oscforge::sendDigitalInputValue(sender, "/input/Jump", value != 0, type != 0));
      assert(strcmp(sender.path, "/input/Jump") == 0);
      assert(sender.wasInt == (type != 0));
      assert(sender.value == value);
    }
  }
}
