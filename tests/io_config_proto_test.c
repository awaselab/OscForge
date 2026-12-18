#include <assert.h>
#include <stdint.h>

#include "pb_decode.h"
#include "pb_encode.h"
#include "proto/osc_forge.pb.h"

int main(void) {
  const uint8_t old_config[] = {0x08, 0x01, 0x12, 0x04, 0x08, 0x03, 0x10, 0x01};
  oscforge_IoConfig config = oscforge_IoConfig_init_zero;
  pb_istream_t input = pb_istream_from_buffer(old_config, sizeof(old_config));
  assert(pb_decode(&input, oscforge_IoConfig_fields, &config));
  assert(config.schema_version == 1);
  assert(config.bindings_count == 1);
  assert(config.bindings[0].pin == 3);
  assert(config.bindings[0].mode == oscforge_IoMode_IO_MODE_DIGITAL_INPUT);
  assert(config.bindings[0].value_type == oscforge_IoValueType_IO_VALUE_BOOL);

  config.bindings[0].value_type = oscforge_IoValueType_IO_VALUE_INT32;
  uint8_t encoded[oscforge_IoConfig_size];
  pb_ostream_t output = pb_ostream_from_buffer(encoded, sizeof(encoded));
  assert(pb_encode(&output, oscforge_IoConfig_fields, &config));

  oscforge_IoConfig restored = oscforge_IoConfig_init_zero;
  input = pb_istream_from_buffer(encoded, output.bytes_written);
  assert(pb_decode(&input, oscforge_IoConfig_fields, &restored));
  assert(restored.bindings_count == 1);
  assert(restored.bindings[0].value_type == oscforge_IoValueType_IO_VALUE_INT32);
  return 0;
}
