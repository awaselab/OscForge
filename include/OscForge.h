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
    uint16_t localPort = 8000U;
    // OscQuery mode only: exact mDNS `_oscjson._tcp` instance name to target.
    // Empty selects the first compatible service.
    String oscQueryServiceName;
  };

  enum class OperationMode : uint8_t {
    Standalone = 0,
    UsbDirect = 1,
    Hybrid = 2,
    // A USB host relays values as OSC; direct OSC output is stopped.
    PcRelay = 3,
  };

  enum class OscType : uint8_t {
    Int32 = 0,
    Float = 1,
    String = 2,
    Boolean = 3,
    Vector3 = 4,
  };

  using OscIntCallback = void (*)(const char* path, int32_t value);
  using OscFloatCallback = void (*)(const char* path, float value);
  using OscStringCallback = void (*)(const char* path, const char* value);
  using OscBoolCallback = void (*)(const char* path, bool value);
  using OscVector3Callback = void (*)(const char* path, float x, float y, float z);
  using OscCallback = OscFloatCallback;

  OscForge();
  ~OscForge();

  void begin(Stream& serial = Serial);
  void update();

  void addNode(const char* oscPath, OscType type, const char* description = "");
  bool send(const char* oscPath, int32_t value);
  bool send(const char* oscPath, float value);
  bool send(const char* oscPath, const char* value);
  bool send(const char* oscPath, bool value);
  bool sendVector3(const char* oscPath, float x, float y, float z);
  void onReceive(OscIntCallback callback);
  void onReceive(OscFloatCallback callback);
  void onReceive(OscStringCallback callback);
  void onReceive(OscBoolCallback callback);
  void onReceive(OscVector3Callback callback);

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
