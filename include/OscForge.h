#pragma once

#include <Arduino.h>
#include <memory>

class OscForgeImpl;

class OscForge {
 public:
  enum class TransportMode : uint8_t {
    OscQuery = 0,
    DirectUdp = 1,
  };

  struct NetworkConfig {
    String deviceName;
    String wifiSsid;
    String wifiPassword;
    bool useDhcp = true;
    String staticIp;
    String subnetMask;
    String gateway;
    TransportMode transportMode = TransportMode::OscQuery;
    String remoteHost;
    uint16_t remotePort = 9000U;
  };

  enum class OperationMode : uint8_t {
    Standalone = 0,
    UsbDirect = 1,
    Hybrid = 2,
  };

  OscForge();
  ~OscForge();

  void begin(Stream& serial = Serial);
  void update();

  bool processIncomingByte(uint8_t value);
  bool sendSyncRequest(bool requestUsbMode, uint32_t clientVersion = 1U);
  bool sendPing();
  bool loadConfig();
  bool saveConfig();
  void setNetworkConfig(const NetworkConfig& config);
  NetworkConfig networkConfig() const;

  OperationMode mode() const;
  bool isUsbDirectMode() const;

 private:
  std::unique_ptr<OscForgeImpl> impl_;
};
