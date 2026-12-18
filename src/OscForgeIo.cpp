#include <LittleFS.h>
#include <pb_decode.h>
#include <pb_encode.h>

#include <algorithm>
#include <cmath>
#include <cstring>

#include "BoardProfile.h"
#include "OscForgeAnalogInput.h"
#include "OscForgeDigitalInput.h"
#include "OscForgeImpl.h"

namespace {

constexpr size_t kMaxBindings =
    sizeof(oscforge_IoConfig::bindings) / sizeof(oscforge_IoConfig::bindings[0]);
constexpr size_t kMaxBoardPins =
    sizeof(oscforge_BoardInfoResponse::pins) / sizeof(oscforge_BoardInfoResponse::pins[0]);
constexpr uint32_t kMinAnalogIntervalMs = 50U;
constexpr uint32_t kAnalogSamples = 4U;
constexpr float kAnalogDeadband = 0.01F;

uint8_t gIoConfigBuffer[oscforge_IoConfig_size];

template <size_t N>
void copyText(char (&target)[N], const char* source) {
  strncpy(target, source == nullptr ? "" : source, N - 1U);
  target[N - 1U] = '\0';
}

bool isEnabled(const oscforge_IoBinding& binding) {
  return binding.mode != oscforge_IoMode_IO_MODE_DISABLED;
}

bool isValidOscPath(const char* path) {
  const size_t length = strlen(path);
  if (length < 2U || path[0] != '/' || path[length - 1U] == '/') {
    return false;
  }
  for (size_t index = 0; index < length; ++index) {
    const char c = path[index];
    // OSC 1.0 reserves these characters for address pattern matching.
    if (c <= ' ' || strchr("#*,?[]{}", c) != nullptr) {
      return false;
    }
    if (c == '/' && index + 1U < length && path[index + 1U] == '/') {
      return false;
    }
  }
  return true;
}

}  // namespace

bool OscForgeImpl::validateIoConfig(const oscforge_IoConfig& config, String* error) const {
  for (pb_size_t index = 0; index < config.bindings_count; ++index) {
    const oscforge_IoBinding& binding = config.bindings[index];
    const String prefix = String("binding ") + static_cast<unsigned>(index) + ": ";
    if (binding.value_type != oscforge_IoValueType_IO_VALUE_BOOL &&
        binding.value_type != oscforge_IoValueType_IO_VALUE_INT32) {
      *error = prefix + "unsupported value type";
      return false;
    }
    if (binding.mode != oscforge_IoMode_IO_MODE_DIGITAL_INPUT &&
        binding.value_type == oscforge_IoValueType_IO_VALUE_INT32) {
      *error = prefix + "int32 is only supported for digital input";
      return false;
    }
    if (binding.analog_scale_enabled &&
        binding.mode != oscforge_IoMode_IO_MODE_ANALOG_INPUT) {
      *error = prefix + "analog output range is only supported for analog input";
      return false;
    }
    if (!isEnabled(binding)) {
      continue;
    }

    const bool isAnalogInput = binding.mode == oscforge_IoMode_IO_MODE_ANALOG_INPUT;
    if (!isAnalogInput && binding.mode != oscforge_IoMode_IO_MODE_DIGITAL_INPUT &&
        binding.mode != oscforge_IoMode_IO_MODE_DIGITAL_OUTPUT) {
      *error = prefix + "unsupported mode";
      return false;
    }
    const oscforge::BoardPin* pin = oscforge::findBoardPin(binding.pin);
    if (pin == nullptr) {
      *error = prefix + "GPIO" + static_cast<unsigned>(binding.pin) + " is not usable on this board";
      return false;
    }
    if (isAnalogInput && !oscforge::supportsAnalogInput(*pin)) {
      *error = prefix + "analog input requires an ADC1 pin";
      return false;
    }
    if (isAnalogInput && (binding.debounce_ms != 0U ||
                          (binding.interval_ms != 0U && binding.interval_ms < kMinAnalogIntervalMs))) {
      *error = prefix + "analog input requires debounce_ms=0 and interval_ms=0 or >=50";
      return false;
    }
    if (isAnalogInput && binding.analog_scale_enabled &&
        (!std::isfinite(binding.analog_min) || !std::isfinite(binding.analog_max) ||
         binding.analog_min >= binding.analog_max)) {
      *error = prefix + "analog output range must have finite min < max";
      return false;
    }
    if (binding.mode == oscforge_IoMode_IO_MODE_DIGITAL_INPUT && !pin->canInput) {
      *error = prefix + "GPIO" + static_cast<unsigned>(binding.pin) + " cannot be an input";
      return false;
    }
    if (binding.mode == oscforge_IoMode_IO_MODE_DIGITAL_OUTPUT && !pin->canOutput) {
      *error = prefix + "GPIO" + static_cast<unsigned>(binding.pin) + " cannot be an output";
      return false;
    }
    if (binding.pull != oscforge_IoPull_IO_PULL_NONE &&
        (binding.mode != oscforge_IoMode_IO_MODE_DIGITAL_INPUT || !pin->hasPull)) {
      *error = prefix + "pull resistor is not available here";
      return false;
    }
    if (binding.debounce_ms > kIoMaxTimingMs || binding.interval_ms > kIoMaxTimingMs) {
      *error = prefix + "timing must be <= 60000 ms";
      return false;
    }
    if (!isValidOscPath(binding.osc_path)) {
      *error = prefix + "invalid OSC path";
      return false;
    }

    for (pb_size_t other = 0; other < index; ++other) {
      const oscforge_IoBinding& previous = config.bindings[other];
      if (!isEnabled(previous)) {
        continue;
      }
      if (previous.pin == binding.pin) {
        *error = prefix + "GPIO" + static_cast<unsigned>(binding.pin) + " is used twice";
        return false;
      }
      if (strcmp(previous.osc_path, binding.osc_path) == 0) {
        *error = prefix + "OSC path is used twice";
        return false;
      }
    }

    for (const OscNode& node : nodes_) {
      if (!node.managed && node.path == binding.osc_path) {
        *error = prefix + "OSC path is already used by the sketch";
        return false;
      }
    }
  }
  return true;
}

void OscForgeImpl::releaseIoPins() {
  for (pb_size_t index = 0; index < ioConfig_.bindings_count; ++index) {
    const oscforge_IoBinding& binding = ioConfig_.bindings[index];
    if (isEnabled(binding)) {
      pinMode(binding.pin, INPUT);
    }
  }
  nodes_.erase(std::remove_if(nodes_.begin(), nodes_.end(),
                              [](const OscNode& node) { return node.managed; }),
               nodes_.end());
  ioRuntime_.clear();
}

void OscForgeImpl::applyIoConfig(const oscforge_IoConfig& config) {
  releaseIoPins();
  ioConfig_ = config;
  ioConfig_.schema_version = kIoSchemaVersion;
  ioRuntime_.assign(ioConfig_.bindings_count, IoRuntime{});

  const uint32_t now = millis();
  for (pb_size_t index = 0; index < ioConfig_.bindings_count; ++index) {
    const oscforge_IoBinding& binding = ioConfig_.bindings[index];
    if (!isEnabled(binding)) {
      continue;
    }

    const bool isAnalogInput = binding.mode == oscforge_IoMode_IO_MODE_ANALOG_INPUT;
    const bool isDigitalInput = binding.mode == oscforge_IoMode_IO_MODE_DIGITAL_INPUT;
    if (isAnalogInput) {
      // Older firmware must not interpret this saved mode as a digital output.
      ioConfig_.schema_version = kAnalogIoSchemaVersion;
      pinMode(binding.pin, INPUT);
      ioRuntime_[index].lastSampleMs = now;
    } else if (isDigitalInput) {
      switch (binding.pull) {
        case oscforge_IoPull_IO_PULL_UP:
          pinMode(binding.pin, INPUT_PULLUP);
          break;
        case oscforge_IoPull_IO_PULL_DOWN:
          pinMode(binding.pin, INPUT_PULLDOWN);
          break;
        default:
          pinMode(binding.pin, INPUT);
          break;
      }
      IoRuntime& runtime = ioRuntime_[index];
      runtime.rawLevel = (digitalRead(binding.pin) == HIGH) != binding.inverted;
      runtime.stableLevel = runtime.rawLevel;
      runtime.lastChangeMs = now;
      runtime.lastSentMs = now;
    } else {
      pinMode(binding.pin, OUTPUT);
      digitalWrite(binding.pin, binding.inverted ? HIGH : LOW);
    }

    OscNode node;
    node.path = binding.osc_path;
    if (isAnalogInput) {
      node.type = OscForge::OscType::Float;
    } else if (isDigitalInput && binding.value_type == oscforge_IoValueType_IO_VALUE_INT32) {
      node.type = OscForge::OscType::Int32;
    } else {
      node.type = OscForge::OscType::Boolean;
    }
    node.description = binding.description;
    node.managed = true;
    // OSCQuery ACCESS: 1 = read-only (device reports), 2 = write-only (device accepts).
    node.access = isDigitalInput || isAnalogInput ? 1U : 2U;
    nodes_.push_back(node);
  }
}

bool OscForgeImpl::loadIoConfig() {
  if (!ensureFilesystemMounted() || !LittleFS.exists(kIoConfigPath)) {
    return false;
  }

  File file = LittleFS.open(kIoConfigPath, "r");
  if (!file) {
    return false;
  }
  const size_t length = file.read(gIoConfigBuffer, sizeof(gIoConfigBuffer));
  file.close();

  oscforge_IoConfig loaded = oscforge_IoConfig_init_default;
  pb_istream_t stream = pb_istream_from_buffer(gIoConfigBuffer, length);
  String error;
  if (!pb_decode(&stream, oscforge_IoConfig_fields, &loaded) ||
      (loaded.schema_version != kIoSchemaVersion && loaded.schema_version != kAnalogIoSchemaVersion) ||
      !validateIoConfig(loaded, &error)) {
    return false;
  }

  applyIoConfig(loaded);
  return true;
}

bool OscForgeImpl::saveIoConfig() {
  if (!ensureFilesystemMounted()) {
    return false;
  }

  pb_ostream_t stream = pb_ostream_from_buffer(gIoConfigBuffer, sizeof(gIoConfigBuffer));
  if (!pb_encode(&stream, oscforge_IoConfig_fields, &ioConfig_)) {
    return false;
  }

  // Write then rename so a power loss never leaves a half-written config behind.
  static constexpr const char* kTempPath = "/oscforge_io.tmp";
  File file = LittleFS.open(kTempPath, "w");
  if (!file) {
    return false;
  }
  const size_t written = file.write(gIoConfigBuffer, stream.bytes_written);
  file.close();
  if (written != stream.bytes_written) {
    LittleFS.remove(kTempPath);
    return false;
  }
  // LittleFS rename atomically replaces the destination; removing it first would open a gap.
  return LittleFS.rename(kTempPath, kIoConfigPath);
}

void OscForgeImpl::updateIo() {
  const uint32_t now = millis();
  for (pb_size_t index = 0; index < ioConfig_.bindings_count; ++index) {
    const oscforge_IoBinding& binding = ioConfig_.bindings[index];
    IoRuntime& runtime = ioRuntime_[index];
    if (binding.mode == oscforge_IoMode_IO_MODE_ANALOG_INPUT) {
      const uint32_t interval = std::max(binding.interval_ms, kMinAnalogIntervalMs);
      if (now - runtime.lastSampleMs >= interval) {
        runtime.lastSampleMs = now;
        uint32_t sum = 0U;
        for (uint32_t sample = 0U; sample < kAnalogSamples; ++sample) {
          sum += analogRead(binding.pin);
        }
        const float normalized =
            std::min(static_cast<float>(sum) / (4095.0F * kAnalogSamples), 1.0F);
        const float input = oscforge::normalizeAnalogInput(normalized, binding.inverted);
        const float value = oscforge::scaleAnalogInput(
            input, binding.analog_scale_enabled, binding.analog_min, binding.analog_max);
        const float delta = input - runtime.lastAnalogValue;
        if ((runtime.lastAnalogValue < 0.0F || delta >= kAnalogDeadband ||
             delta <= -kAnalogDeadband ||
             ((input == 0.0F || input == 1.0F) && delta != 0.0F)) &&
            send(binding.osc_path, value)) {
          runtime.lastAnalogValue = input;
        }
      }
      continue;
    }
    if (binding.mode != oscforge_IoMode_IO_MODE_DIGITAL_INPUT) {
      continue;
    }

    const bool level = (digitalRead(binding.pin) == HIGH) != binding.inverted;
    if (level != runtime.rawLevel) {
      runtime.rawLevel = level;
      runtime.lastChangeMs = now;
    }

    const bool settled = now - runtime.lastChangeMs >= binding.debounce_ms;
    const bool changed = settled && runtime.rawLevel != runtime.stableLevel;
    const bool periodic =
        binding.interval_ms > 0U && now - runtime.lastSentMs >= binding.interval_ms;
    if (changed) {
      runtime.stableLevel = runtime.rawLevel;
    }
    if (changed || periodic) {
      runtime.lastSentMs = now;
      oscforge::sendDigitalInputValue(
          *this, binding.osc_path, runtime.stableLevel,
          binding.value_type == oscforge_IoValueType_IO_VALUE_INT32);
    }
  }
}

bool OscForgeImpl::applyIoOutput(const char* oscPath, bool value) {
  for (pb_size_t index = 0; index < ioConfig_.bindings_count; ++index) {
    const oscforge_IoBinding& binding = ioConfig_.bindings[index];
    if (binding.mode == oscforge_IoMode_IO_MODE_DIGITAL_OUTPUT &&
        strcmp(binding.osc_path, oscPath) == 0) {
      digitalWrite(binding.pin, value != binding.inverted ? HIGH : LOW);
      return true;
    }
  }
  return false;
}

bool OscForgeImpl::dispatchBool(const char* oscPath, bool value) {
  bool handled = applyIoOutput(oscPath, value);
  if (boolReceiveCallback_ != nullptr) {
    boolReceiveCallback_(oscPath, value);
    handled = true;
  }
  return handled;
}

bool OscForgeImpl::handleIoConfigGetRequest() {
  oscforge_OscForgePacket packet = oscforge_OscForgePacket_init_default;
  packet.sequence = nextSequence_++;
  packet.which_payload = oscforge_OscForgePacket_io_config_get_resp_tag;
  oscforge_IoConfigGetResponse& response = packet.payload.io_config_get_resp;
  response.ok = true;
  response.has_config = true;
  response.config = ioConfig_;
  copyText(response.message, "io config snapshot");
  return sendPacketMessage(packet);
}

bool OscForgeImpl::handleIoConfigSetRequest(const oscforge_IoConfigSetRequest& request) {
  oscforge_IoConfig requested = oscforge_IoConfig_init_default;
  if (request.has_config) {
    requested = request.config;
  }

  String error;
  bool ok = validateIoConfig(requested, &error);
  if (ok) {
    applyIoConfig(requested);
    if (request.persist) {
      ok = saveIoConfig();
      if (!ok) {
        error = "io config applied but could not be saved";
      }
    }
  }

  oscforge_OscForgePacket packet = oscforge_OscForgePacket_init_default;
  packet.sequence = nextSequence_++;
  packet.which_payload = oscforge_OscForgePacket_io_config_set_resp_tag;
  oscforge_IoConfigSetResponse& response = packet.payload.io_config_set_resp;
  response.ok = ok;
  copyText(response.message, ok ? "io config updated" : error.c_str());
  return sendPacketMessage(packet);
}

bool OscForgeImpl::handleBoardInfoRequest() {
  oscforge_OscForgePacket packet = oscforge_OscForgePacket_init_default;
  packet.sequence = nextSequence_++;
  packet.which_payload = oscforge_OscForgePacket_board_info_resp_tag;
  oscforge_BoardInfoResponse& response = packet.payload.board_info_resp;
  copyText(response.board, oscforge::kBoardName);
  response.firmware_ver = firmwareVersion_;
  response.max_bindings = kMaxBindings;

  for (const oscforge::BoardPin& pin : oscforge::kBoardPins) {
    if ((!pin.canInput && !pin.canOutput) || response.pins_count >= kMaxBoardPins) {
      continue;
    }
    oscforge_PinInfo& info = response.pins[response.pins_count++];
    info.gpio = pin.gpio;
    copyText(info.label, pin.label);
    info.can_input = pin.canInput;
    info.can_output = pin.canOutput;
    info.has_pull = pin.hasPull;
    info.strapping = pin.strapping;
    info.can_analog_input = oscforge::supportsAnalogInput(pin);
  }
  return sendPacketMessage(packet);
}
