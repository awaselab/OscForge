#include <Arduino.h>

#include "OscForge.h"

namespace {

constexpr char kVector3Path[] = "/oscforge/vector3";
constexpr uint32_t kSendIntervalMs = 1000U;

OscForge oscForge;
uint32_t lastSentMs = 0U;

}  // namespace

void setup() {
  Serial.begin(115200);
  oscForge.begin(Serial);
  oscForge.addNode(kVector3Path, OscForge::OscType::Vector3, "Vector3 test");
}

void loop() {
  oscForge.update();

  const uint32_t now = millis();
  if (now - lastSentMs >= kSendIntervalMs) {
    lastSentMs = now;
    const bool sent = oscForge.sendVector3(kVector3Path, 0.125F, 0.5F, -0.75F);
    Serial.printf("Vector3 %s: 0.125, 0.5, -0.75\n", sent ? "sent" : "not sent");
  }
}
