#pragma once

#include <Arduino.h>
#include <stdint.h>
#include <vector>

#include "OscForge.h"
#include "proto/osc_forge.pb.h"

class OscForgeImpl {
 public:
  enum class OperationMode : uint8_t {
    Standalone = 0,
    UsbDirect = 1,
    Hybrid = 2,
  };

  OscForgeImpl();
  ~OscForgeImpl();

  void begin(Stream& serial);
  void update();
  bool processIncomingByte(uint8_t value);

  bool sendSyncRequest(bool requestUsbMode, uint32_t clientVersion = 1U);
  bool sendPing();
  bool loadConfig();
  bool saveConfig();
  void setNetworkConfig(const OscForge::NetworkConfig& config);
  OscForge::NetworkConfig networkConfig() const;

  OperationMode mode() const;
  bool isUsbDirectMode() const;

 private:
  bool handlePacket(const oscforge_OscForgePacket& packet);
  bool handleSyncRequest(const oscforge_SyncRequest& request);
  bool handlePing(const oscforge_Ping& ping);
  bool handlePong(const oscforge_Pong& pong);
  bool handleConfigGetRequest(const oscforge_ConfigGetRequest& request);
  bool handleConfigSetRequest(const oscforge_ConfigSetRequest& request);
  bool sendPacketMessage(const oscforge_OscForgePacket& packet);
  bool decodeFrame();
  bool writeFrame(const uint8_t* payload, size_t payloadLength);
  bool ensureFilesystemMounted();
  void fillDeviceConfig(oscforge_DeviceConfig* output) const;
  void fillWifiConfig(oscforge_WifiConfig* output, bool includeSensitive) const;
  void applyDeviceConfig(const oscforge_DeviceConfig& input);
  void applyWifiConfig(const oscforge_WifiConfig& input);

  Stream* serial_ = nullptr;
  std::vector<uint8_t> receiveBuffer_;
  OscForge::NetworkConfig config_;
  OperationMode mode_ = OperationMode::Standalone;
  uint32_t lastPingMs_ = 0U;
  uint32_t nextSequence_ = 1U;
  uint32_t firmwareVersion_ = 1U;
  bool synced_ = false;
  bool filesystemMounted_ = false;
  static constexpr uint32_t kModeTimeoutMs = 3000U;
  static constexpr const char* kConfigPath = "/oscforge.cfg";
};
