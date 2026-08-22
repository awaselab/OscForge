#include <Arduino.h>

#include "OscForge.h"

OscForge oscForge;

void setup() {
  Serial.begin(115200);
  oscForge.begin(Serial);
}

void loop() {
  oscForge.update();
}
