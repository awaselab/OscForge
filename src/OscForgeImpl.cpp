#include "OscForgeImpl.h"

#include <algorithm>
#include <cstring>
#include <ESPmDNS.h>
#include <HTTPClient.h>
#include <LittleFS.h>
#include <WiFi.h>
#include <mdns.h>
#include <pb_decode.h>
#include <pb_encode.h>

#include "COBS.h"
#include "OscQueryDiscovery.h"
#include "OscQuerySelect.h"

namespace {

constexpr size_t kDecodedBufferSize = 3072U;
constexpr size_t kEncodedBufferSize = kDecodedBufferSize + kDecodedBufferSize / 254U + 2U;
static_assert(oscforge_OscForgePacket_size <= kDecodedBufferSize,
              "Protobuf packet exceeds the decoded frame buffer");

// Frame scratch buffers are static to keep large protobuf frames off the loop task stack.
uint8_t gDecodedFrame[kDecodedBufferSize];
uint8_t gEncodedFrame[kEncodedBufferSize];
uint8_t gOutgoingFrame[kDecodedBufferSize];
oscforge_OscForgePacket gIncomingPacket;
constexpr size_t kMaxOscPacketSize = 1024U;
constexpr size_t kMaxServiceNameBytes = 63U;
constexpr uint32_t kDiscoveryTaskStack = 8192U;

// Non-empty so a job launched with an empty name filter is still recorded.
String discoveryKeyFor(const String& serviceName) {
  return String("n:") + serviceName;
}
constexpr char kServiceNameKey[] = "osc_query_service_name=";

bool isValidServiceName(const String& name) {
  return name.length() <= kMaxServiceNameBytes && name.indexOf('\r') < 0 &&
         name.indexOf('\n') < 0;
}

String trimTrailingNewline(String value) {
  value.trim();
  return value;
}

template <size_t N>
void copyToProtoString(char (&target)[N], const String& source) {
  const size_t copyLength = std::min(source.length(), N > 0 ? N - 1U : 0U);
  memset(target, 0, N);
  if (copyLength > 0) {
    memcpy(target, source.c_str(), copyLength);
  }
}

void appendPaddedString(std::vector<uint8_t>* buffer, const char* value) {
  const size_t length = strlen(value) + 1U;
  buffer->insert(buffer->end(), value, value + length);
  while ((buffer->size() % 4U) != 0U) {
    buffer->push_back(0U);
  }
}

bool readPaddedString(const uint8_t* packet, size_t packetLength, size_t* offset,
                      String* value) {
  if (*offset >= packetLength) {
    return false;
  }

  const size_t start = *offset;
  size_t end = start;
  while (end < packetLength && packet[end] != 0U) {
    ++end;
  }
  if (end >= packetLength) {
    return false;
  }

  *value = String(reinterpret_cast<const char*>(packet + start));
  *offset = (end + 4U) & ~static_cast<size_t>(3U);
  return *offset <= packetLength;
}

uint32_t readBigEndianUint32(const uint8_t* data) {
  return (static_cast<uint32_t>(data[0]) << 24U) |
         (static_cast<uint32_t>(data[1]) << 16U) |
         (static_cast<uint32_t>(data[2]) << 8U) |
         static_cast<uint32_t>(data[3]);
}

String escapeJson(const String& input) {
  String output;
  output.reserve(input.length() + 8U);
  for (size_t index = 0; index < input.length(); ++index) {
    const char value = input[index];
    switch (value) {
      case '"':
        output += "\\\"";
        break;
      case '\\':
        output += "\\\\";
        break;
      case '\n':
        output += "\\n";
        break;
      case '\r':
        output += "\\r";
        break;
      case '\t':
        output += "\\t";
        break;
      default:
        if (static_cast<uint8_t>(value) >= 0x20U) {
          output += value;
        }
        break;
    }
  }
  return output;
}

String normalizeOscPath(const String& path) {
  if (path.isEmpty()) {
    return "/";
  }

  String normalized = path;
  const int queryIndex = normalized.indexOf('?');
  if (queryIndex >= 0) {
    normalized = normalized.substring(0, queryIndex);
  }
  if (!normalized.startsWith("/")) {
    normalized = "/" + normalized;
  }
  while (normalized.length() > 1U && normalized.endsWith("/")) {
    normalized.remove(normalized.length() - 1U);
  }
  return normalized;
}

String sanitizeHostname(const String& input) {
  String hostname;
  hostname.reserve(input.length());
  for (size_t index = 0; index < input.length(); ++index) {
    char value = input[index];
    if (value >= 'A' && value <= 'Z') {
      value = static_cast<char>(value - 'A' + 'a');
    }
    if ((value >= 'a' && value <= 'z') || (value >= '0' && value <= '9') ||
        value == '-') {
      hostname += value;
    } else if (!hostname.isEmpty() && !hostname.endsWith("-")) {
      hostname += '-';
    }
  }
  while (hostname.endsWith("-")) {
    hostname.remove(hostname.length() - 1U);
  }
  return hostname.isEmpty() ? String("oscforge") : hostname;
}

const char* oscQueryTypeTag(OscForge::OscType type) {
  switch (type) {
    case OscForge::OscType::Int32:
      return "i";
    case OscForge::OscType::Float:
      return "f";
    case OscForge::OscType::String:
      return "s";
    case OscForge::OscType::Boolean:
      return "T";
    case OscForge::OscType::Vector3:
      return "fff";
  }
  return "";
}

uint16_t jsonUint16(const String& json, const char* key) {
  const String marker = String("\"") + key + "\"";
  const int keyIndex = json.indexOf(marker);
  if (keyIndex < 0) {
    return 0U;
  }
  const int separatorIndex = json.indexOf(':', keyIndex + marker.length());
  if (separatorIndex < 0) {
    return 0U;
  }
  const long value = json.substring(separatorIndex + 1).toInt();
  return value > 0 && value <= 65535L ? static_cast<uint16_t>(value) : 0U;
}

bool jsonStringEquals(const String& json, const char* key, const char* expected) {
  const String marker = String("\"") + key + "\"";
  const int keyIndex = json.indexOf(marker);
  if (keyIndex < 0) {
    return false;
  }
  const int separatorIndex = json.indexOf(':', keyIndex + marker.length());
  const int startQuote = json.indexOf('"', separatorIndex + 1);
  const int endQuote = json.indexOf('"', startQuote + 1);
  if (separatorIndex < 0 || startQuote < 0 || endQuote < 0) {
    return false;
  }
  return json.substring(startQuote + 1, endQuote).equalsIgnoreCase(expected);
}

String jsonString(const String& json, const char* key) {
  const String marker = String("\"") + key + "\"";
  const int keyIndex = json.indexOf(marker);
  if (keyIndex < 0) {
    return String();
  }
  const int separatorIndex = json.indexOf(':', keyIndex + marker.length());
  const int startQuote = json.indexOf('"', separatorIndex + 1);
  const int endQuote = json.indexOf('"', startQuote + 1);
  if (separatorIndex < 0 || startQuote < 0 || endQuote < 0) {
    return String();
  }
  return json.substring(startQuote + 1, endQuote);
}

}  // namespace

OscForgeImpl::OscForgeImpl() : discoveryMailbox_(new oscforge::OscQueryDiscoveryMailbox()) {}

OscForgeImpl::~OscForgeImpl() {
  discoveryMailbox_->cancel();
  if (oscQueryServer_) {
    oscQueryServer_->stop();
  }
  udp_.stop();
  if (mdnsInitialized_) {
    MDNS.end();
  }
}

void OscForgeImpl::begin(Stream& serial) {
  serial_ = &serial;
  ensureFilesystemMounted();
  loadConfig();
  loadIoConfig();
  lastPingMs_ = millis();
  updateNetwork();
}

void OscForgeImpl::update() {
  if (serial_) {
    while (serial_->available() > 0) {
      processIncomingByte(static_cast<uint8_t>(serial_->read()));
    }
  }

  if (mode_ != OperationMode::Standalone && (millis() - lastPingMs_ > kModeTimeoutMs)) {
    mode_ = OperationMode::Standalone;
    synced_ = false;
  }

  updateNetwork();
  updateIo();
}

bool OscForgeImpl::processIncomingByte(uint8_t value) {
  if (value == 0x00) {
    return decodeFrame();
  }

  // Decoded COBS output is always shorter than its input, so this bound protects gDecodedFrame.
  if (receiveBuffer_.size() >= kDecodedBufferSize) {
    receiveBuffer_.clear();
    return false;
  }

  receiveBuffer_.push_back(value);
  return true;
}

void OscForgeImpl::addNode(const char* oscPath, OscForge::OscType type,
                           const char* description) {
  if (oscPath == nullptr || oscPath[0] != '/') {
    return;
  }

  const auto existing = std::find_if(
      nodes_.begin(), nodes_.end(),
      [oscPath](const OscNode& node) { return node.path == oscPath; });
  if (existing != nodes_.end()) {
    if (existing->managed) {
      return;
    }
    existing->type = type;
    existing->description = description == nullptr ? "" : description;
    return;
  }

  OscNode node;
  node.path = oscPath;
  node.type = type;
  node.description = description == nullptr ? "" : description;
  nodes_.push_back(node);
}

bool OscForgeImpl::send(const char* oscPath, int32_t value) {
  if (!findNode(oscPath, OscForge::OscType::Int32)) {
    return false;
  }

  const uint32_t encoded = static_cast<uint32_t>(value);
  const uint8_t payload[4] = {
      static_cast<uint8_t>(encoded >> 24U), static_cast<uint8_t>(encoded >> 16U),
      static_cast<uint8_t>(encoded >> 8U), static_cast<uint8_t>(encoded)};
  bool sent = false;
  if (sendsUsbValues()) {
    sent = sendUsbValue(oscPath, value);
  }
  if (sendsDirectOsc()) {
    sent = sendOscMessage(oscPath, "i", payload, sizeof(payload)) || sent;
  }
  return sent;
}

bool OscForgeImpl::send(const char* oscPath, float value) {
  if (!findNode(oscPath, OscForge::OscType::Float)) {
    return false;
  }

  uint32_t encoded = 0U;
  static_assert(sizeof(encoded) == sizeof(value), "float must be 32-bit");
  memcpy(&encoded, &value, sizeof(encoded));
  const uint8_t payload[4] = {
      static_cast<uint8_t>(encoded >> 24U), static_cast<uint8_t>(encoded >> 16U),
      static_cast<uint8_t>(encoded >> 8U), static_cast<uint8_t>(encoded)};
  bool sent = false;
  if (sendsUsbValues()) {
    sent = sendUsbValue(oscPath, value);
  }
  if (sendsDirectOsc()) {
    sent = sendOscMessage(oscPath, "f", payload, sizeof(payload)) || sent;
  }
  return sent;
}

bool OscForgeImpl::send(const char* oscPath, const char* value) {
  if (value == nullptr || !findNode(oscPath, OscForge::OscType::String)) {
    return false;
  }

  std::vector<uint8_t> payload;
  appendPaddedString(&payload, value);
  bool sent = false;
  if (sendsUsbValues()) {
    sent = sendUsbValue(oscPath, value);
  }
  if (sendsDirectOsc()) {
    sent = sendOscMessage(oscPath, "s", payload.data(), payload.size()) || sent;
  }
  return sent;
}

bool OscForgeImpl::send(const char* oscPath, bool value) {
  if (!findNode(oscPath, OscForge::OscType::Boolean)) {
    return false;
  }

  bool sent = false;
  if (sendsUsbValues()) {
    sent = sendUsbValue(oscPath, value);
  }
  if (sendsDirectOsc()) {
    sent = sendOscMessage(oscPath, value ? "T" : "F", nullptr, 0U) || sent;
  }
  return sent;
}

bool OscForgeImpl::sendVector3(const char* oscPath, float x, float y, float z) {
  if (!findNode(oscPath, OscForge::OscType::Vector3)) {
    return false;
  }

  uint8_t payload[12];
  oscforge::encodeFloat32BigEndian(x, payload);
  oscforge::encodeFloat32BigEndian(y, payload + 4U);
  oscforge::encodeFloat32BigEndian(z, payload + 8U);

  bool sent = false;
  if (sendsUsbValues()) {
    sent = sendUsbVector3(oscPath, x, y, z);
  }
  if (sendsDirectOsc()) {
    sent = sendOscMessage(oscPath, "fff", payload, sizeof(payload)) || sent;
  }
  return sent;
}

void OscForgeImpl::onReceive(OscForge::OscIntCallback callback) {
  intReceiveCallback_ = callback;
}

void OscForgeImpl::onReceive(OscForge::OscFloatCallback callback) {
  floatReceiveCallback_ = callback;
}

void OscForgeImpl::onReceive(OscForge::OscStringCallback callback) {
  stringReceiveCallback_ = callback;
}

void OscForgeImpl::onReceive(OscForge::OscBoolCallback callback) {
  boolReceiveCallback_ = callback;
}

void OscForgeImpl::onReceive(OscForge::OscVector3Callback callback) {
  vector3ReceiveCallback_ = callback;
}

bool OscForgeImpl::sendSyncRequest(bool requestUsbMode, uint32_t clientVersion) {
  oscforge_SyncRequest request = oscforge_SyncRequest_init_default;
  request.client_version = clientVersion;
  request.request_usb_mode = requestUsbMode;

  oscforge_OscForgePacket packet = oscforge_OscForgePacket_init_default;
  packet.sequence = nextSequence_++;
  packet.which_payload = oscforge_OscForgePacket_sync_req_tag;
  packet.payload.sync_req = request;
  return sendPacketMessage(packet);
}

bool OscForgeImpl::sendPing() {
  oscforge_Ping ping = oscforge_Ping_init_default;
  ping.timestamp = millis();

  oscforge_OscForgePacket packet = oscforge_OscForgePacket_init_default;
  packet.sequence = nextSequence_++;
  packet.which_payload = oscforge_OscForgePacket_ping_tag;
  packet.payload.ping = ping;
  return sendPacketMessage(packet);
}

bool OscForgeImpl::loadConfig() {
  if (!ensureFilesystemMounted()) {
    return false;
  }

  if (!LittleFS.exists(kConfigPath)) {
    return false;
  }

  File file = LittleFS.open(kConfigPath, "r");
  if (!file) {
    return false;
  }

  OscForge::NetworkConfig loaded;
  while (file.available()) {
    String rawLine = file.readStringUntil('\n');
    if (rawLine.startsWith(kServiceNameKey)) {
      if (rawLine.endsWith("\r")) {
        rawLine.remove(rawLine.length() - 1U);
      }
      loaded.oscQueryServiceName = rawLine.substring(sizeof(kServiceNameKey) - 1U);
      continue;
    }

    String line = trimTrailingNewline(rawLine);
    const int separatorIndex = line.indexOf('=');
    if (separatorIndex <= 0) {
      continue;
    }

    const String key = line.substring(0, separatorIndex);
    const String value = line.substring(separatorIndex + 1);

    if (key == "device_name") {
      loaded.deviceName = value;
    } else if (key == "wifi_ssid") {
      loaded.wifiSsid = value;
    } else if (key == "wifi_password") {
      loaded.wifiPassword = value;
    } else if (key == "use_dhcp") {
      loaded.useDhcp = value != "0";
    } else if (key == "static_ip") {
      loaded.staticIp = value;
    } else if (key == "subnet_mask") {
      loaded.subnetMask = value;
    } else if (key == "gateway") {
      loaded.gateway = value;
    } else if (key == "transport_mode") {
      loaded.transportMode = (value == "1") ? OscForge::TransportMode::DirectUdp
                                            : OscForge::TransportMode::OscQuery;
    } else if (key == "remote_host") {
      loaded.remoteHost = value;
    } else if (key == "remote_port") {
      const long port = value.toInt();
      loaded.remotePort =
          port > 0L && port <= 65535L ? static_cast<uint16_t>(port) : 9000U;
    } else if (key == "local_port") {
      const long port = value.toInt();
      loaded.localPort =
          port > 0L && port <= 65535L ? static_cast<uint16_t>(port) : 8000U;
    }
  }

  file.close();
  if (loaded.remotePort == 0U) {
    loaded.remotePort = 9000U;
  }
  if (loaded.localPort == 0U) {
    loaded.localPort = 8000U;
  }
  config_ = loaded;
  networkConfigDirty_ = true;
  return true;
}

bool OscForgeImpl::saveConfig() {
  if (!isValidServiceName(config_.oscQueryServiceName) || !ensureFilesystemMounted()) {
    return false;
  }

  File file = LittleFS.open(kConfigPath, "w");
  if (!file) {
    return false;
  }

  file.printf("device_name=%s\n", config_.deviceName.c_str());
  file.printf("wifi_ssid=%s\n", config_.wifiSsid.c_str());
  file.printf("wifi_password=%s\n", config_.wifiPassword.c_str());
  file.printf("use_dhcp=%u\n", config_.useDhcp ? 1U : 0U);
  file.printf("static_ip=%s\n", config_.staticIp.c_str());
  file.printf("subnet_mask=%s\n", config_.subnetMask.c_str());
  file.printf("gateway=%s\n", config_.gateway.c_str());
  file.printf("transport_mode=%u\n",
              config_.transportMode == OscForge::TransportMode::DirectUdp ? 1U : 0U);
  file.printf("remote_host=%s\n", config_.remoteHost.c_str());
  file.printf("remote_port=%u\n", static_cast<unsigned>(config_.remotePort));
  file.printf("local_port=%u\n", static_cast<unsigned>(config_.localPort));
  file.printf("%s%s\n", kServiceNameKey, config_.oscQueryServiceName.c_str());
  file.close();
  return true;
}

void OscForgeImpl::setNetworkConfig(const OscForge::NetworkConfig& config) {
  stopNetwork();
  config_ = config;
  if (config_.remotePort == 0U) {
    config_.remotePort = 9000U;
  }
  if (config_.localPort == 0U) {
    config_.localPort = 8000U;
  }
  networkConfigDirty_ = true;
}

OscForge::NetworkConfig OscForgeImpl::networkConfig() const {
  return config_;
}

OscForgeImpl::OperationMode OscForgeImpl::mode() const {
  return mode_;
}

bool OscForgeImpl::isUsbDirectMode() const {
  return mode_ == OperationMode::UsbDirect;
}

bool OscForgeImpl::sendsUsbValues() const {
  return mode_ != OperationMode::Standalone;
}

bool OscForgeImpl::sendsDirectOsc() const {
  // In USB-only and PC relay modes the host owns OSC output; never send both.
  return mode_ == OperationMode::Standalone || mode_ == OperationMode::Hybrid;
}

bool OscForgeImpl::handlePacket(const oscforge_OscForgePacket& packet) {
  switch (packet.which_payload) {
    case oscforge_OscForgePacket_osc_bundle_tag:
      return handleOscBundle(packet.payload.osc_bundle);
    case oscforge_OscForgePacket_sync_req_tag:
      return handleSyncRequest(packet.payload.sync_req);
    case oscforge_OscForgePacket_ping_tag:
      return handlePing(packet.payload.ping);
    case oscforge_OscForgePacket_pong_tag:
      return handlePong(packet.payload.pong);
    case oscforge_OscForgePacket_config_get_req_tag:
      return handleConfigGetRequest(packet.payload.config_get_req);
    case oscforge_OscForgePacket_config_set_req_tag:
      return handleConfigSetRequest(packet.payload.config_set_req);
    case oscforge_OscForgePacket_io_config_get_req_tag:
      return handleIoConfigGetRequest();
    case oscforge_OscForgePacket_io_config_set_req_tag:
      return handleIoConfigSetRequest(packet.payload.io_config_set_req);
    case oscforge_OscForgePacket_board_info_req_tag:
      return handleBoardInfoRequest();
    default:
      return false;
  }
}

bool OscForgeImpl::handleOscBundle(const oscforge_OscBundle& bundle) {
  if (bundle.params_count == 0U) {
    return false;
  }

  if (findNode(bundle.address, OscForge::OscType::Vector3) != nullptr) {
    if (bundle.params_count != 3U || vector3ReceiveCallback_ == nullptr) {
      return false;
    }
    for (size_t index = 0; index < 3U; ++index) {
      if (bundle.params[index].which_value != oscforge_OscParam_val_float_tag) {
        return false;
      }
    }
    const oscforge::Vector3 value{bundle.params[0].value.val_float,
                                  bundle.params[1].value.val_float,
                                  bundle.params[2].value.val_float};
    return dispatchVector3(bundle.address, value);
  }

  if (bundle.params_count != 1U) {
    return false;
  }
  const oscforge_OscParam& parameter = bundle.params[0];
  switch (parameter.which_value) {
    case oscforge_OscParam_val_int_tag:
      if (intReceiveCallback_ == nullptr) {
        return false;
      }
      intReceiveCallback_(bundle.address, parameter.value.val_int);
      return true;
    case oscforge_OscParam_val_float_tag:
      if (floatReceiveCallback_ == nullptr) {
        return false;
      }
      floatReceiveCallback_(bundle.address, parameter.value.val_float);
      return true;
    case oscforge_OscParam_val_str_tag:
      if (stringReceiveCallback_ == nullptr) {
        return false;
      }
      stringReceiveCallback_(bundle.address, parameter.value.val_str);
      return true;
    case oscforge_OscParam_val_bool_tag:
      return dispatchBool(bundle.address, parameter.value.val_bool);
    default:
      return false;
  }
}

bool OscForgeImpl::handleSyncRequest(const oscforge_SyncRequest& request) {
  if (request.request_pc_relay) {
    mode_ = OperationMode::PcRelay;
  } else if (request.request_usb_mode) {
    mode_ = config_.wifiSsid.isEmpty() ? OperationMode::UsbDirect : OperationMode::Hybrid;
  } else {
    mode_ = OperationMode::Standalone;
  }
  synced_ = true;
  lastPingMs_ = millis();

  oscforge_SyncResponse response = oscforge_SyncResponse_init_default;
  response.synced = true;
  response.mode = static_cast<oscforge_SyncResponse_OperationMode>(mode_);
  response.firmware_ver = firmwareVersion_;

  oscforge_OscForgePacket packet = oscforge_OscForgePacket_init_default;
  packet.sequence = nextSequence_++;
  packet.which_payload = oscforge_OscForgePacket_sync_resp_tag;
  packet.payload.sync_resp = response;
  return sendPacketMessage(packet);
}

bool OscForgeImpl::handlePing(const oscforge_Ping& ping) {
  lastPingMs_ = millis();

  oscforge_Pong pong = oscforge_Pong_init_default;
  pong.timestamp = ping.timestamp;
  pong.mode = static_cast<oscforge_SyncResponse_OperationMode>(mode_);

  oscforge_OscForgePacket packet = oscforge_OscForgePacket_init_default;
  packet.sequence = nextSequence_++;
  packet.which_payload = oscforge_OscForgePacket_pong_tag;
  packet.payload.pong = pong;
  return sendPacketMessage(packet);
}

bool OscForgeImpl::handlePong(const oscforge_Pong& pong) {
  (void)pong;
  lastPingMs_ = millis();
  return true;
}

bool OscForgeImpl::handleConfigGetRequest(const oscforge_ConfigGetRequest& request) {
  oscforge_ConfigGetResponse response = oscforge_ConfigGetResponse_init_default;
  response.ok = true;
  response.has_device = true;
  response.has_wifi = true;
  fillDeviceConfig(&response.device);
  fillWifiConfig(&response.wifi, request.include_sensitive);
  copyToProtoString(response.message, "config snapshot");

  oscforge_OscForgePacket packet = oscforge_OscForgePacket_init_default;
  packet.sequence = nextSequence_++;
  packet.which_payload = oscforge_OscForgePacket_config_get_resp_tag;
  packet.payload.config_get_resp = response;
  return sendPacketMessage(packet);
}

bool OscForgeImpl::handleConfigSetRequest(const oscforge_ConfigSetRequest& request) {
  bool valid = true;
  if (request.has_device) {
    valid = request.device.osc_target_port <= 65535U &&
            request.device.osc_local_port <= 65535U &&
            isValidServiceName(String(request.device.osc_query_service_name));
  }
  if (valid && request.has_wifi && strlen(request.wifi.ssid) > 0U &&
      !request.wifi.use_dhcp) {
    IPAddress localIp;
    IPAddress gateway;
    IPAddress subnet;
    valid = localIp.fromString(request.wifi.static_ip) &&
            gateway.fromString(request.wifi.gateway) &&
            subnet.fromString(request.wifi.subnet_mask);
  }

  bool persisted = valid;
  if (valid) {
    stopNetwork();
    if (request.has_device) {
      applyDeviceConfig(request.device);
    }
    if (request.has_wifi) {
      applyWifiConfig(request.wifi);
    }
    networkConfigDirty_ = true;
    if (request.persist) {
      persisted = saveConfig();
    }
  }

  oscforge_ConfigSetResponse response = oscforge_ConfigSetResponse_init_default;
  response.ok = persisted;
  copyToProtoString(response.message,
                    !valid ? "invalid config"
                           : (persisted ? "config updated" : "config update failed"));

  oscforge_OscForgePacket packet = oscforge_OscForgePacket_init_default;
  packet.sequence = nextSequence_++;
  packet.which_payload = oscforge_OscForgePacket_config_set_resp_tag;
  packet.payload.config_set_resp = response;
  return sendPacketMessage(packet);
}

void OscForgeImpl::fillDeviceConfig(oscforge_DeviceConfig* output) const {
  copyToProtoString(output->device_name, config_.deviceName);
  output->transport_mode =
      (config_.transportMode == OscForge::TransportMode::DirectUdp)
          ? oscforge_TransportMode_TRANSPORT_DIRECT_UDP
          : oscforge_TransportMode_TRANSPORT_OSCQUERY;
  copyToProtoString(output->osc_target_host, config_.remoteHost);
  output->osc_target_port = config_.remotePort;
  output->osc_local_port = config_.localPort;
  copyToProtoString(output->osc_query_service_name, config_.oscQueryServiceName);
}

void OscForgeImpl::fillWifiConfig(oscforge_WifiConfig* output, bool includeSensitive) const {
  copyToProtoString(output->ssid, config_.wifiSsid);
  if (includeSensitive) {
    copyToProtoString(output->password, config_.wifiPassword);
  } else {
    copyToProtoString(output->password, "");
  }
  output->use_dhcp = config_.useDhcp;
  copyToProtoString(output->static_ip, config_.staticIp);
  copyToProtoString(output->subnet_mask, config_.subnetMask);
  copyToProtoString(output->gateway, config_.gateway);
}

void OscForgeImpl::applyDeviceConfig(const oscforge_DeviceConfig& input) {
  config_.deviceName = String(input.device_name);
  config_.transportMode =
      (input.transport_mode == oscforge_TransportMode_TRANSPORT_DIRECT_UDP)
          ? OscForge::TransportMode::DirectUdp
          : OscForge::TransportMode::OscQuery;
  config_.remoteHost = String(input.osc_target_host);
  config_.remotePort =
      input.osc_target_port > 0U && input.osc_target_port <= 65535U
          ? static_cast<uint16_t>(input.osc_target_port)
          : 9000U;
  config_.localPort =
      input.osc_local_port > 0U && input.osc_local_port <= 65535U
          ? static_cast<uint16_t>(input.osc_local_port)
          : 8000U;
  config_.oscQueryServiceName = String(input.osc_query_service_name);
}

void OscForgeImpl::applyWifiConfig(const oscforge_WifiConfig& input) {
  config_.wifiSsid = String(input.ssid);
  config_.wifiPassword = String(input.password);
  config_.useDhcp = input.use_dhcp;
  config_.staticIp = String(input.static_ip);
  config_.subnetMask = String(input.subnet_mask);
  config_.gateway = String(input.gateway);
}

bool OscForgeImpl::sendUsbValue(const char* oscPath, int32_t value) {
  oscforge_OscForgePacket packet = oscforge_OscForgePacket_init_default;
  if (strlen(oscPath) >= sizeof(packet.payload.osc_bundle.address)) {
    return false;
  }
  packet.sequence = nextSequence_++;
  packet.which_payload = oscforge_OscForgePacket_osc_bundle_tag;
  copyToProtoString(packet.payload.osc_bundle.address, String(oscPath));
  packet.payload.osc_bundle.params_count = 1U;
  oscforge_OscParam& parameter = packet.payload.osc_bundle.params[0];
  copyToProtoString(parameter.key, "value");
  parameter.which_value = oscforge_OscParam_val_int_tag;
  parameter.value.val_int = value;
  return sendPacketMessage(packet);
}

bool OscForgeImpl::sendUsbValue(const char* oscPath, float value) {
  oscforge_OscForgePacket packet = oscforge_OscForgePacket_init_default;
  if (strlen(oscPath) >= sizeof(packet.payload.osc_bundle.address)) {
    return false;
  }
  packet.sequence = nextSequence_++;
  packet.which_payload = oscforge_OscForgePacket_osc_bundle_tag;
  copyToProtoString(packet.payload.osc_bundle.address, String(oscPath));
  packet.payload.osc_bundle.params_count = 1U;
  oscforge_OscParam& parameter = packet.payload.osc_bundle.params[0];
  copyToProtoString(parameter.key, "value");
  parameter.which_value = oscforge_OscParam_val_float_tag;
  parameter.value.val_float = value;
  return sendPacketMessage(packet);
}

bool OscForgeImpl::sendUsbValue(const char* oscPath, const char* value) {
  oscforge_OscForgePacket packet = oscforge_OscForgePacket_init_default;
  if (strlen(oscPath) >= sizeof(packet.payload.osc_bundle.address) ||
      strlen(value) >= sizeof(packet.payload.osc_bundle.params[0].value.val_str)) {
    return false;
  }
  packet.sequence = nextSequence_++;
  packet.which_payload = oscforge_OscForgePacket_osc_bundle_tag;
  copyToProtoString(packet.payload.osc_bundle.address, String(oscPath));
  packet.payload.osc_bundle.params_count = 1U;
  oscforge_OscParam& parameter = packet.payload.osc_bundle.params[0];
  copyToProtoString(parameter.key, "value");
  parameter.which_value = oscforge_OscParam_val_str_tag;
  copyToProtoString(parameter.value.val_str, String(value));
  return sendPacketMessage(packet);
}

bool OscForgeImpl::sendUsbValue(const char* oscPath, bool value) {
  oscforge_OscForgePacket packet = oscforge_OscForgePacket_init_default;
  if (strlen(oscPath) >= sizeof(packet.payload.osc_bundle.address)) {
    return false;
  }
  packet.sequence = nextSequence_++;
  packet.which_payload = oscforge_OscForgePacket_osc_bundle_tag;
  copyToProtoString(packet.payload.osc_bundle.address, String(oscPath));
  packet.payload.osc_bundle.params_count = 1U;
  oscforge_OscParam& parameter = packet.payload.osc_bundle.params[0];
  copyToProtoString(parameter.key, "value");
  parameter.which_value = oscforge_OscParam_val_bool_tag;
  parameter.value.val_bool = value;
  return sendPacketMessage(packet);
}

bool OscForgeImpl::sendUsbVector3(const char* oscPath, float x, float y, float z) {
  oscforge_OscForgePacket packet = oscforge_OscForgePacket_init_default;
  if (strlen(oscPath) >= sizeof(packet.payload.osc_bundle.address)) {
    return false;
  }
  packet.sequence = nextSequence_++;
  packet.which_payload = oscforge_OscForgePacket_osc_bundle_tag;
  copyToProtoString(packet.payload.osc_bundle.address, String(oscPath));
  packet.payload.osc_bundle.params_count = 3U;
  const float values[] = {x, y, z};
  const char* keys[] = {"x", "y", "z"};
  for (size_t index = 0; index < 3U; ++index) {
    oscforge_OscParam& parameter = packet.payload.osc_bundle.params[index];
    copyToProtoString(parameter.key, keys[index]);
    parameter.which_value = oscforge_OscParam_val_float_tag;
    parameter.value.val_float = values[index];
  }
  return sendPacketMessage(packet);
}

void OscForgeImpl::updateNetwork() {
  if (config_.wifiSsid.isEmpty()) {
    if (networkConfigDirty_ || wifiStarted_ || udpInitialized_) {
      stopNetwork();
      networkConfigDirty_ = false;
    }
    return;
  }

  if (networkConfigDirty_ || !wifiStarted_) {
    startWifi();
    networkConfigDirty_ = false;
  }

  if (WiFi.status() != WL_CONNECTED) {
    if (wifiConnected_) {
      if (oscQueryServer_) {
        oscQueryServer_->stop();
        oscQueryServer_.reset();
      }
      udp_.stop();
      if (mdnsInitialized_) {
        MDNS.end();
      }
      wifiConnected_ = false;
      udpInitialized_ = false;
      mdnsInitialized_ = false;
      cancelDiscovery();
    }
    if (wifiStarted_ && millis() - lastWifiAttemptMs_ >= kWifiRetryMs) {
      WiFi.disconnect();
      startWifi();
    }
    return;
  }

  wifiConnected_ = true;
  if (!udpInitialized_ && !startOscServices()) {
    return;
  }

  handleOscQueryHttp();

  updateDiscovery();

  int packetLength = udp_.parsePacket();
  while (packetLength > 0) {
    if (packetLength <= static_cast<int>(kMaxOscPacketSize)) {
      std::vector<uint8_t> packet(static_cast<size_t>(packetLength));
      const int bytesRead = udp_.read(packet.data(), packet.size());
      if (bytesRead == packetLength) {
        parseOscPacket(packet.data(), packet.size());
      }
    } else {
      udp_.flush();
    }
    packetLength = udp_.parsePacket();
  }
}

void OscForgeImpl::startWifi() {
  if (config_.wifiSsid.isEmpty()) {
    return;
  }

  WiFi.mode(WIFI_STA);
  const String hostname = sanitizeHostname(config_.deviceName);
  WiFi.setHostname(hostname.c_str());

  if (config_.useDhcp) {
    WiFi.config(INADDR_NONE, INADDR_NONE, INADDR_NONE);
  } else {
    IPAddress localIp;
    IPAddress gateway;
    IPAddress subnet;
    if (localIp.fromString(config_.staticIp) && gateway.fromString(config_.gateway) &&
        subnet.fromString(config_.subnetMask)) {
      WiFi.config(localIp, gateway, subnet);
    }
  }

  WiFi.begin(config_.wifiSsid.c_str(), config_.wifiPassword.c_str());
  wifiStarted_ = true;
  lastWifiAttemptMs_ = millis();
}

void OscForgeImpl::stopNetwork() {
  if (oscQueryServer_) {
    oscQueryServer_->stop();
    oscQueryServer_.reset();
  }
  udp_.stop();
  if (mdnsInitialized_) {
    MDNS.end();
  }
  if (wifiStarted_) {
    WiFi.disconnect();
  }

  wifiStarted_ = false;
  wifiConnected_ = false;
  udpInitialized_ = false;
  mdnsInitialized_ = false;
  cancelDiscovery();
}

bool OscForgeImpl::startOscServices() {
  if (WiFi.status() != WL_CONNECTED) {
    return false;
  }

  if (udp_.begin(config_.localPort) == 0U) {
    return false;
  }
  udpInitialized_ = true;

  const String hostname = sanitizeHostname(config_.deviceName);
  mdnsInitialized_ = MDNS.begin(hostname.c_str());
  if (!mdnsInitialized_) {
    udp_.stop();
    udpInitialized_ = false;
    return false;
  }

  oscQueryServer_.reset(new WiFiServer(kOscQueryHttpPort));
  oscQueryServer_->begin();

  MDNS.addService("oscjson", "tcp", kOscQueryHttpPort);
  MDNS.addServiceTxt("oscjson", "tcp", "txtvers", "1");

  if (config_.transportMode == OscForge::TransportMode::DirectUdp) {
    discoveredTargetPort_ = config_.remotePort;
  }
  return true;
}

namespace {

struct DiscoveryJob {
  std::shared_ptr<oscforge::OscQueryDiscoveryMailbox> mailbox;
  uint32_t generation = 0U;
  String serviceName;
  IPAddress localIp;
};

oscforge::OscQueryDiscoveryResult runOscQueryDiscovery(const String& serviceName,
                                                       const IPAddress& localIp) {
  oscforge::OscQueryDiscoveryResult found;
  // ESPmDNS's Arduino wrapper does not expose instance names; use ESP-IDF mDNS directly.
  mdns_result_t* results = nullptr;
  const esp_err_t queryResult = mdns_query_ptr("_oscjson", "_tcp", 3000U, 20U, &results);
  if (queryResult != ESP_OK || results == nullptr) {
    if (results != nullptr) {
      mdns_query_results_free(results);
    }
    return found;
  }
  std::vector<const mdns_result_t*> services;
  for (const mdns_result_t* result = results; result != nullptr; result = result->next) {
    services.push_back(result);
  }

  IPAddress selectedIp;
  uint16_t selectedPort = 0U;
  const int selected = oscforge::selectOscQueryService(
      serviceName.c_str(), services.size(),
      [&services](size_t index) { return services[index]->instance_name; },
      [&](size_t index) {
        const mdns_result_t* service = services[index];
        IPAddress serviceIp;
        for (const mdns_ip_addr_t* addr = service->addr; addr != nullptr; addr = addr->next) {
          if (addr->addr.type == MDNS_IP_PROTOCOL_V4) {
            serviceIp = IPAddress(addr->addr.u_addr.ip4.addr);
            break;
          }
        }
        if (serviceIp == IPAddress() || serviceIp == localIp || service->port == 0U) {
          return false;
        }

        HTTPClient http;
        http.setConnectTimeout(1500);
        http.setTimeout(1500);
        const String url =
            String("http://") + serviceIp.toString() + ":" + service->port + "/?HOST_INFO";
        if (!http.begin(url)) {
          return false;
        }

        const int responseCode = http.GET();
        const String response = responseCode == HTTP_CODE_OK ? http.getString() : String();
        http.end();
        const String transport = jsonString(response, "OSC_TRANSPORT");
        if (responseCode != HTTP_CODE_OK ||
            (!transport.isEmpty() && !jsonStringEquals(response, "OSC_TRANSPORT", "UDP"))) {
          return false;
        }

        uint16_t oscPort = jsonUint16(response, "OSC_PORT");
        if (oscPort == 0U) {
          oscPort = service->port;
        }

        IPAddress oscIp = serviceIp;
        const String advertisedIp = jsonString(response, "OSC_IP");
        if (!advertisedIp.isEmpty() && !oscIp.fromString(advertisedIp)) {
          return false;
        }

        selectedIp = oscIp;
        selectedPort = oscPort;
        return true;
      });
  mdns_query_results_free(results);

  if (selected >= 0) {
    found.found = true;
    found.ip = static_cast<uint32_t>(selectedIp);
    found.port = selectedPort;
  }
  return found;
}

void discoveryTaskEntry(void* arg) {
  std::unique_ptr<DiscoveryJob> job(static_cast<DiscoveryJob*>(arg));
  const oscforge::OscQueryDiscoveryResult result =
      runOscQueryDiscovery(job->serviceName, job->localIp);
  job->mailbox->finish(job->generation, result);
  job.reset();
  vTaskDelete(nullptr);
}

}  // namespace

void OscForgeImpl::cancelDiscovery() {
  discoveryMailbox_->cancel();
  discoveryKey_ = String();
  discoveredTargetIp_ = IPAddress();
  discoveredTargetPort_ = 0U;
  lastDiscoveryMs_ = 0U;
}

void OscForgeImpl::updateDiscovery() {
  const bool wanted = config_.transportMode == OscForge::TransportMode::OscQuery;
  // A changed name filter or mode invalidates the running job and the current target.
  if ((!wanted && !discoveryKey_.isEmpty()) ||
      (wanted && !discoveryKey_.isEmpty() && discoveryKey_ != discoveryKeyFor(config_.oscQueryServiceName))) {
    cancelDiscovery();
  }
  if (!wanted) {
    return;
  }

  oscforge::OscQueryDiscoveryResult result;
  if (discoveryMailbox_->take(&result)) {
    discoveredTargetIp_ = result.found ? IPAddress(result.ip) : IPAddress();
    discoveredTargetPort_ = result.found ? result.port : 0U;
  }

  if (lastDiscoveryMs_ != 0U && millis() - lastDiscoveryMs_ < kDiscoveryRetryMs) {
    return;
  }
  const uint32_t generation = discoveryMailbox_->tryStart();
  if (generation == 0U) {
    return;
  }

  std::unique_ptr<DiscoveryJob> job(new DiscoveryJob());
  job->mailbox = discoveryMailbox_;
  job->generation = generation;
  job->serviceName = config_.oscQueryServiceName;
  job->localIp = WiFi.localIP();
  lastDiscoveryMs_ = millis();
  discoveryKey_ = discoveryKeyFor(config_.oscQueryServiceName);
  if (xTaskCreate(discoveryTaskEntry, "oscq_discover", kDiscoveryTaskStack, job.get(), 1,
                  nullptr) == pdPASS) {
    job.release();
  } else {
    discoveryMailbox_->finish(generation, oscforge::OscQueryDiscoveryResult());
  }
}


bool OscForgeImpl::emitOscPacket(const uint8_t* packet, size_t packetLength) {
  if (!udpInitialized_ || WiFi.status() != WL_CONNECTED || packet == nullptr ||
      packetLength == 0U) {
    return false;
  }

  int started = 0;
  if (config_.transportMode == OscForge::TransportMode::DirectUdp) {
    if (config_.remoteHost.isEmpty() || config_.remotePort == 0U) {
      return false;
    }
    started = udp_.beginPacket(config_.remoteHost.c_str(), config_.remotePort);
  } else {
    if (discoveredTargetPort_ == 0U) {
      return false;
    }
    started = udp_.beginPacket(discoveredTargetIp_, discoveredTargetPort_);
  }

  if (started == 0 || udp_.write(packet, packetLength) != packetLength) {
    udp_.stop();
    udpInitialized_ = false;
    return false;
  }
  return udp_.endPacket() == 1;
}

bool OscForgeImpl::sendOscMessage(const char* oscPath, const char* typeTag,
                                  const uint8_t* payload, size_t payloadLength) {
  if (oscPath == nullptr || typeTag == nullptr || oscPath[0] != '/') {
    return false;
  }

  std::vector<uint8_t> packet;
  packet.reserve(strlen(oscPath) + strlen(typeTag) + payloadLength + 12U);
  appendPaddedString(&packet, oscPath);
  const String typeTags = String(",") + typeTag;
  appendPaddedString(&packet, typeTags.c_str());
  if (payloadLength > 0U) {
    packet.insert(packet.end(), payload, payload + payloadLength);
  }
  if (packet.size() > kMaxOscPacketSize) {
    return false;
  }
  return emitOscPacket(packet.data(), packet.size());
}

bool OscForgeImpl::parseOscPacket(const uint8_t* packet, size_t packetLength) {
  if (packet == nullptr || packetLength < 8U) {
    return false;
  }

  size_t offset = 0U;
  String address;
  String typeTags;
  if (!readPaddedString(packet, packetLength, &offset, &address) ||
      !readPaddedString(packet, packetLength, &offset, &typeTags) ||
      !address.startsWith("/") || !typeTags.startsWith(",") ||
      typeTags.length() < 2U) {
    return false;
  }

  if (typeTags == ",fff") {
    if (!findNode(address.c_str(), OscForge::OscType::Vector3)) {
      return false;
    }
    oscforge::Vector3 value{};
    if (!oscforge::decodeVector3BigEndian(packet + offset, packetLength - offset, &value)) {
      return false;
    }
    return dispatchVector3(address.c_str(), value);
  }

  if (typeTags.length() != 2U) {
    return false;
  }

  OscForge::OscType expectedType = OscForge::OscType::Float;
  switch (typeTags[1]) {
    case 'i': {
      if (offset + 4U > packetLength) {
        return false;
      }
      expectedType = OscForge::OscType::Int32;
      if (!findNode(address.c_str(), expectedType) || intReceiveCallback_ == nullptr) {
        return false;
      }
      const int32_t value = static_cast<int32_t>(readBigEndianUint32(packet + offset));
      intReceiveCallback_(address.c_str(), value);
      return true;
    }
    case 'f': {
      if (offset + 4U > packetLength) {
        return false;
      }
      expectedType = OscForge::OscType::Float;
      if (!findNode(address.c_str(), expectedType) || floatReceiveCallback_ == nullptr) {
        return false;
      }
      const uint32_t encoded = readBigEndianUint32(packet + offset);
      float value = 0.0F;
      memcpy(&value, &encoded, sizeof(value));
      floatReceiveCallback_(address.c_str(), value);
      return true;
    }
    case 's': {
      expectedType = OscForge::OscType::String;
      if (!findNode(address.c_str(), expectedType) || stringReceiveCallback_ == nullptr) {
        return false;
      }
      String value;
      if (!readPaddedString(packet, packetLength, &offset, &value)) {
        return false;
      }
      stringReceiveCallback_(address.c_str(), value.c_str());
      return true;
    }
    case 'T':
    case 'F':
      if (!findNode(address.c_str(), OscForge::OscType::Boolean)) {
        return false;
      }
      return dispatchBool(address.c_str(), typeTags[1] == 'T');
    default:
      return false;
  }
}

void OscForgeImpl::handleOscQueryHttp() {
  if (!oscQueryServer_) {
    return;
  }

  WiFiClient client = oscQueryServer_->available();
  if (!client) {
    return;
  }

  client.setTimeout(100U);
  const String requestLine = client.readStringUntil('\r');
  client.readStringUntil('\n');
  while (client.connected()) {
    String headerLine = client.readStringUntil('\n');
    headerLine.trim();
    if (headerLine.isEmpty()) {
      break;
    }
  }

  const int targetStart = requestLine.indexOf(' ') + 1;
  const int targetEnd = requestLine.indexOf(' ', targetStart);
  if (!requestLine.startsWith("GET ") || targetStart <= 0 || targetEnd <= targetStart) {
    client.print(
        "HTTP/1.1 400 Bad Request\r\nContent-Length: 0\r\nConnection: close\r\n\r\n");
    client.stop();
    return;
  }

  const String requestTarget = requestLine.substring(targetStart, targetEnd);
  const int queryIndex = requestTarget.indexOf('?');
  const String path =
      normalizeOscPath(queryIndex < 0 ? requestTarget : requestTarget.substring(0, queryIndex));
  const String query =
      queryIndex < 0 ? String() : requestTarget.substring(queryIndex + 1);

  bool hostInfoRequested = false;
  int queryOffset = 0;
  while (queryOffset <= static_cast<int>(query.length())) {
    int nextSeparator = query.indexOf('&', queryOffset);
    if (nextSeparator < 0) {
      nextSeparator = query.length();
    }
    const String argument = query.substring(queryOffset, nextSeparator);
    const int valueSeparator = argument.indexOf('=');
    const String argumentName =
        valueSeparator < 0 ? argument : argument.substring(0, valueSeparator);
    if (argumentName == "HOST_INFO") {
      hostInfoRequested = true;
      break;
    }
    if (nextSeparator >= static_cast<int>(query.length())) {
      break;
    }
    queryOffset = nextSeparator + 1;
  }

  String body;
  int statusCode = 200;
  const char* statusText = "OK";
  if (hostInfoRequested) {
    body = String("{\"NAME\":\"") + escapeJson(config_.deviceName) +
           "\",\"OSC_IP\":\"" + WiFi.localIP().toString() +
           "\",\"OSC_PORT\":" + String(config_.localPort) +
           ",\"OSC_TRANSPORT\":\"UDP\",\"EXTENSIONS\":{"
           "\"ACCESS\":true,\"DESCRIPTION\":true,\"TYPE\":true}}";
  } else if (!query.isEmpty()) {
    statusCode = 400;
    statusText = "Bad Request";
    body = "{\"ERROR\":\"unsupported query\"}";
  } else {
    body = buildOscQueryJson(path);
  }

  if (body.isEmpty()) {
    statusCode = 404;
    statusText = "Not Found";
    body = "{\"ERROR\":\"not found\"}";
  }

  client.printf("HTTP/1.1 %d %s\r\n", statusCode, statusText);
  client.print(
      "Content-Type: application/json\r\nAccess-Control-Allow-Origin: *\r\n"
      "Connection: close\r\nContent-Length: ");
  client.print(body.length());
  client.print("\r\n\r\n");
  client.print(body);
  client.stop();
}

String OscForgeImpl::buildOscQueryJson(const String& path) const {
  if (path == "/") {
    return buildOscQueryNodeJson(path);
  }

  const String prefix = path + "/";
  const auto found = std::find_if(
      nodes_.begin(), nodes_.end(), [&path, &prefix](const OscNode& node) {
        return node.path == path || node.path.startsWith(prefix);
      });
  return found == nodes_.end() ? String() : buildOscQueryNodeJson(path);
}

String OscForgeImpl::buildOscQueryNodeJson(const String& path) const {
  const OscNode* exactNode = nullptr;
  std::vector<String> childNames;
  const String prefix = path == "/" ? String("/") : path + "/";

  for (const OscNode& node : nodes_) {
    if (node.path == path) {
      exactNode = &node;
      continue;
    }
    if (!node.path.startsWith(prefix)) {
      continue;
    }

    const String remainder = node.path.substring(prefix.length());
    const int separatorIndex = remainder.indexOf('/');
    const String child =
        separatorIndex < 0 ? remainder : remainder.substring(0, separatorIndex);
    if (!child.isEmpty() &&
        std::find(childNames.begin(), childNames.end(), child) == childNames.end()) {
      childNames.push_back(child);
    }
  }

  String json = String("{\"FULL_PATH\":\"") + escapeJson(path) + "\"";
  if (exactNode != nullptr) {
    json += String(",\"DESCRIPTION\":\"") + escapeJson(exactNode->description) + "\"";
    json += String(",\"TYPE\":\"") + oscQueryTypeTag(exactNode->type) + "\"";
    json += String(",\"ACCESS\":") + exactNode->access;
  }
  if (!childNames.empty()) {
    json += ",\"CONTENTS\":{";
    for (size_t index = 0; index < childNames.size(); ++index) {
      if (index > 0U) {
        json += ',';
      }
      const String childPath =
          path == "/" ? String("/") + childNames[index] : path + "/" + childNames[index];
      json += String("\"") + escapeJson(childNames[index]) + "\":" +
              buildOscQueryNodeJson(childPath);
    }
    json += '}';
  }
  json += '}';
  return json;
}

const OscForgeImpl::OscNode* OscForgeImpl::findNode(
    const char* oscPath, OscForge::OscType type) const {
  if (oscPath == nullptr) {
    return nullptr;
  }
  const auto found = std::find_if(
      nodes_.begin(), nodes_.end(), [oscPath, type](const OscNode& node) {
        return node.path == oscPath && node.type == type;
      });
  return found == nodes_.end() ? nullptr : &(*found);
}

bool OscForgeImpl::sendPacketMessage(const oscforge_OscForgePacket& packet) {
  if (!serial_) {
    return false;
  }

  pb_ostream_t stream = pb_ostream_from_buffer(gOutgoingFrame, sizeof(gOutgoingFrame));
  if (!pb_encode(&stream, oscforge_OscForgePacket_fields, &packet)) {
    return false;
  }

  return writeFrame(gOutgoingFrame, stream.bytes_written);
}

bool OscForgeImpl::decodeFrame() {
  if (receiveBuffer_.empty()) {
    return false;
  }

  const size_t decodedLength =
      oscforge::cobsDecode(receiveBuffer_.data(), receiveBuffer_.size(), gDecodedFrame);
  receiveBuffer_.clear();
  if (decodedLength == 0U) {
    return false;
  }

  static const oscforge_OscForgePacket kEmptyPacket = oscforge_OscForgePacket_init_default;
  gIncomingPacket = kEmptyPacket;
  pb_istream_t stream = pb_istream_from_buffer(gDecodedFrame, decodedLength);
  if (!pb_decode(&stream, oscforge_OscForgePacket_fields, &gIncomingPacket)) {
    return false;
  }

  return handlePacket(gIncomingPacket);
}

bool OscForgeImpl::writeFrame(const uint8_t* payload, size_t payloadLength) {
  if (!serial_) {
    return false;
  }

  if (payloadLength > kDecodedBufferSize) {
    return false;
  }
  const size_t encodedLength = oscforge::cobsEncode(payload, payloadLength, gEncodedFrame);
  if (encodedLength == 0U || encodedLength >= sizeof(gEncodedFrame)) {
    return false;
  }

  const size_t bytesWritten = serial_->write(gEncodedFrame, encodedLength);
  if (bytesWritten != encodedLength) {
    return false;
  }

  return serial_->write(static_cast<uint8_t>(0x00)) == 1U;
}

bool OscForgeImpl::ensureFilesystemMounted() {
  if (filesystemMounted_) {
    return true;
  }

  filesystemMounted_ = LittleFS.begin(true);
  return filesystemMounted_;
}
