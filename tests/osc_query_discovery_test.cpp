#include <assert.h>

#include "OscQueryDiscovery.h"

int main() {
  oscforge::OscQueryDiscoveryMailbox mailbox;
  oscforge::OscQueryDiscoveryResult out;
  oscforge::OscQueryDiscoveryResult hit;
  hit.found = true;
  hit.ip = 0x0100007FU;
  hit.port = 9000U;

  const uint32_t first = mailbox.tryStart();
  assert(first != 0U);
  assert(mailbox.tryStart() == 0U);
  assert(!mailbox.take(&out));
  mailbox.finish(first, hit);
  assert(mailbox.take(&out) && out.found && out.port == 9000U);
  assert(!mailbox.take(&out));

  // A cancelled job never publishes, and its slot is busy until it finishes.
  const uint32_t second = mailbox.tryStart();
  mailbox.cancel();
  assert(mailbox.tryStart() == 0U);
  mailbox.finish(second, hit);
  assert(!mailbox.take(&out));

  // A "not found" result is published so stale targets can be cleared.
  const uint32_t third = mailbox.tryStart();
  assert(third != 0U && third != second);
  mailbox.finish(third, oscforge::OscQueryDiscoveryResult());
  assert(mailbox.take(&out) && !out.found);
  return 0;
}
