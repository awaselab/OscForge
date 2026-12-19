#include <assert.h>
#include <stdint.h>

#include <vector>

#include "../examples/TGAM1/ThinkGearParser.h"

struct Value {
  uint8_t code;
  uint8_t value;
};

static void packet(ThinkGearParser& parser, const std::vector<uint8_t>& payload,
                   std::vector<Value>& values, bool validChecksum = true) {
  const auto handle = [&values](uint8_t code, uint8_t value) {
    values.push_back({code, value});
  };
  parser.feed(0xAA, handle);
  parser.feed(0xAA, handle);
  parser.feed(static_cast<uint8_t>(payload.size()), handle);
  uint8_t sum = 0;
  for (uint8_t byte : payload) {
    sum = static_cast<uint8_t>(sum + byte);
    parser.feed(byte, handle);
  }
  parser.feed(static_cast<uint8_t>(~sum ^ (validChecksum ? 0 : 1)), handle);
}

int main() {
  ThinkGearParser parser;
  std::vector<Value> values;
  packet(parser, {0x02, 32, 0x01, 126, 0x04, 18, 0x05, 96}, values);
  assert(values.size() == 3);
  assert(values[0].code == 0x02 && values[0].value == 32);
  assert(values[1].code == 0x04 && values[1].value == 18);
  assert(values[2].code == 0x05 && values[2].value == 96);

  values.clear();
  packet(parser, {0x04, 42}, values, false);
  packet(parser, {0x04, 42, 0x80, 2, 0xAA}, values);
  packet(parser, {0x04, 42, 0x55}, values);
  packet(parser, {0x04, 42, 0x80}, values);
  assert(values.empty());

  packet(parser, {0x55, 0x04, 10, 0x80, 2, 0xAA, 0xAA, 0x05, 50}, values);
  assert(values.size() == 1 && values[0].code == 0x05 && values[0].value == 50);

  values.clear();
  const auto handle = [&values](uint8_t code, uint8_t value) {
    values.push_back({code, value});
  };
  for (uint8_t byte : {uint8_t(0xAA), uint8_t(0x00), uint8_t(0xAA), uint8_t(0xAA),
                       uint8_t(0xAB), uint8_t(0xAA), uint8_t(0xAA), uint8_t(0xAA),
                       uint8_t(2), uint8_t(0x04), uint8_t(75), uint8_t(0xB0)}) {
    parser.feed(byte, handle);
  }
  assert(values.size() == 1 && values[0].code == 0x04 && values[0].value == 75);

  values.clear();
  packet(parser, {}, values);
  std::vector<uint8_t> maximum(169, 0);
  maximum[0] = 0x80;
  maximum[1] = 167;
  packet(parser, maximum, values);
  packet(parser, {0x02, 200}, values);
  assert(values.size() == 1 && values[0].code == 0x02 && values[0].value == 200);
}
