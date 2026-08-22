#include "OscForgeImpl.h"

#include <algorithm>
#include <cstring>
#include <LittleFS.h>
#include <pb_decode.h>
#include <pb_encode.h>

#include "COBS.h"

namespace {

constexpr size_t kEncodedBufferSize = 1024U;
constexpr size_t kDecodedBufferSize = 1024U;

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

}  // namespace

OscForgeImpl::OscForgeImpl() = default;

OscForgeImpl::~OscForgeImpl() = default;

void OscForgeImpl::begin(Stream& serial) {
  serial_ = &serial;
  ensureFilesystemMounted();
  loadConfig();
  lastPingMs_ = millis();
}

void OscForgeImpl::update() {
  if (!serial_) {
    return;
  }

  while (serial_->available() > 0) {
    processIncomingByte(static_cast<uint8_t>(serial_->read()));
  }

  if (mode_ == OperationMode::UsbDirect && (millis() - lastPingMs_ > kModeTimeoutMs)) {
    mode_ = OperationMode::Standalone;
    synced_ = false;
  }
}

bool OscForgeImpl::processIncomingByte(uint8_t value) {
  if (value == 0x00) {
    return decodeFrame();
  }

  if (receiveBuffer_.size() >= kEncodedBufferSize) {
    receiveBuffer_.clear();
    return false;
  }

  receiveBuffer_.push_back(value);
  return true;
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
    String line = trimTrailingNewline(file.readStringUntil('\n'));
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
      loaded.remotePort = static_cast<uint16_t>(value.toInt());
    }
  }

  file.close();
  config_ = loaded;
  return true;
}

bool OscForgeImpl::saveConfig() {
  if (!ensureFilesystemMounted()) {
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
  file.close();
  return true;
}

void OscForgeImpl::setNetworkConfig(const OscForge::NetworkConfig& config) {
  config_ = config;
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

bool OscForgeImpl::handlePacket(const oscforge_OscForgePacket& packet) {
  switch (packet.which_payload) {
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
    default:
      return false;
  }
}

bool OscForgeImpl::handleSyncRequest(const oscforge_SyncRequest& request) {
  mode_ = request.request_usb_mode ? OperationMode::UsbDirect : OperationMode::Standalone;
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
  applyDeviceConfig(request.device);
  applyWifiConfig(request.wifi);

  bool persisted = true;
  if (request.persist) {
    persisted = saveConfig();
  }

  oscforge_ConfigSetResponse response = oscforge_ConfigSetResponse_init_default;
  response.ok = persisted;
  copyToProtoString(response.message, persisted ? "config updated" : "config update failed");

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
  config_.remotePort = static_cast<uint16_t>(input.osc_target_port);
}

void OscForgeImpl::applyWifiConfig(const oscforge_WifiConfig& input) {
  config_.wifiSsid = String(input.ssid);
  if (strlen(input.password) > 0) {
    config_.wifiPassword = String(input.password);
  }
  config_.useDhcp = input.use_dhcp;
  config_.staticIp = String(input.static_ip);
  config_.subnetMask = String(input.subnet_mask);
  config_.gateway = String(input.gateway);
}

bool OscForgeImpl::sendPacketMessage(const oscforge_OscForgePacket& packet) {
  if (!serial_) {
    return false;
  }

  uint8_t buffer[kDecodedBufferSize] = {0};
  pb_ostream_t stream = pb_ostream_from_buffer(buffer, sizeof(buffer));
  if (!pb_encode(&stream, oscforge_OscForgePacket_fields, &packet)) {
    return false;
  }

  return writeFrame(buffer, stream.bytes_written);
}

bool OscForgeImpl::decodeFrame() {
  if (receiveBuffer_.empty()) {
    return false;
  }

  uint8_t decoded[kDecodedBufferSize] = {0};
  const size_t decodedLength =
      oscforge::cobsDecode(receiveBuffer_.data(), receiveBuffer_.size(), decoded);
  receiveBuffer_.clear();
  if (decodedLength == 0U) {
    return false;
  }

  oscforge_OscForgePacket packet = oscforge_OscForgePacket_init_default;
  pb_istream_t stream = pb_istream_from_buffer(decoded, decodedLength);
  if (!pb_decode(&stream, oscforge_OscForgePacket_fields, &packet)) {
    return false;
  }

  return handlePacket(packet);
}

bool OscForgeImpl::writeFrame(const uint8_t* payload, size_t payloadLength) {
  if (!serial_) {
    return false;
  }

  uint8_t encoded[kEncodedBufferSize] = {0};
  const size_t encodedLength = oscforge::cobsEncode(payload, payloadLength, encoded);
  if (encodedLength == 0U || encodedLength >= sizeof(encoded)) {
    return false;
  }

  const size_t bytesWritten = serial_->write(encoded, encodedLength);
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
