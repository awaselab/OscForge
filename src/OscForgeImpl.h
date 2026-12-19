#pragma once

#include <Arduino.h>
#include <IPAddress.h>
#include <WiFiUdp.h>
#include <memory>
#include <stdint.h>
#include <vector>

#include "OscForge.h"
#include "OscForgeRotaryEncoder.h"
#include "OscForgeVector3.h"
#include "OscQueryDiscovery.h"
#include "proto/osc_forge.pb.h"

class WiFiServer;

class OscForgeImpl {
 public:
 enum class OperationMode : uint8_t {
   Standalone = 0,
   UsbDirect = 1,
   Hybrid = 2,
   PcRelay = 3,
 };

 struct OscNode {
   String path;
   OscForge::OscType type = OscForge::OscType::Float;
   String description;
   bool managed = false;
   uint8_t access = 3U;
 };

 struct IoRuntime {
   bool rawLevel = false;
   bool stableLevel = false;
   uint32_t lastChangeMs = 0U;
   uint32_t lastSentMs = 0U;
   uint32_t lastSampleMs = 0U;
   float lastAnalogValue = -1.0F;
   oscforge::RotaryEncoderDecoder encoder;
   int32_t encoderValue = 0;
   bool encoderInitialSent = false;
 };

 OscForgeImpl();
 ~OscForgeImpl();

 void begin(Stream& serial);
 void update();
 bool processIncomingByte(uint8_t value);

 void addNode(const char* oscPath, OscForge::OscType type, const char* description);
 bool sendVector3(const char* oscPath, float x, float y, float z);
 bool send(const char* oscPath, int32_t value);
 bool send(const char* oscPath, float value);
 bool send(const char* oscPath, const char* value);
 bool send(const char* oscPath, bool value);
 void onReceive(OscForge::OscIntCallback callback);
 void onReceive(OscForge::OscFloatCallback callback);
 void onReceive(OscForge::OscStringCallback callback);
 void onReceive(OscForge::OscBoolCallback callback);
 void onReceive(OscForge::OscVector3Callback callback);

 bool sendSyncRequest(bool requestUsbMode, uint32_t clientVersion = 1U);
 bool sendPing();
 bool loadConfig();
 bool saveConfig();
 void setNetworkConfig(const OscForge::NetworkConfig& config);
 OscForge::NetworkConfig networkConfig() const;

 OperationMode mode() const;
 bool isUsbDirectMode() const;

 private:
 bool sendsUsbValues() const;
 bool sendsDirectOsc() const;
 bool handlePacket(const oscforge_OscForgePacket& packet);
 bool handleOscBundle(const oscforge_OscBundle& bundle);
 bool handleSyncRequest(const oscforge_SyncRequest& request);
 bool handlePing(const oscforge_Ping& ping);
 bool handlePong(const oscforge_Pong& pong);
 bool handleConfigGetRequest(const oscforge_ConfigGetRequest& request);
 bool handleConfigSetRequest(const oscforge_ConfigSetRequest& request);
 bool handleIoConfigGetRequest();
 bool handleIoConfigSetRequest(const oscforge_IoConfigSetRequest& request);
 bool handleBoardInfoRequest();
 bool validateIoConfig(const oscforge_IoConfig& config, String* error) const;
 void applyIoConfig(const oscforge_IoConfig& config);
 void releaseIoPins();
 bool loadIoConfig();
 bool saveIoConfig();
 void updateIo();
 bool applyIoOutput(const char* oscPath, bool value);
 bool dispatchBool(const char* oscPath, bool value);
 bool dispatchVector3(const char* oscPath, const oscforge::Vector3& value);
 bool sendPacketMessage(const oscforge_OscForgePacket& packet);
 bool sendUsbValue(const char* oscPath, int32_t value);
 bool sendUsbValue(const char* oscPath, float value);
 bool sendUsbValue(const char* oscPath, const char* value);
 bool sendUsbValue(const char* oscPath, bool value);
 bool sendUsbVector3(const char* oscPath, float x, float y, float z);
 bool decodeFrame();
 bool writeFrame(const uint8_t* payload, size_t payloadLength);
 bool ensureFilesystemMounted();
 void updateNetwork();
 void startWifi();
 void stopNetwork();
 bool startOscServices();
 void updateDiscovery();
 void cancelDiscovery();
 bool emitOscPacket(const uint8_t* packet, size_t packetLength);
 bool sendOscMessage(const char* oscPath, const char* typeTag, const uint8_t* payload,
                     size_t payloadLength);
 bool parseOscPacket(const uint8_t* packet, size_t packetLength);
 void handleOscQueryHttp();
 String buildOscQueryJson(const String& path) const;
 String buildOscQueryNodeJson(const String& path) const;
 const OscNode* findNode(const char* oscPath, OscForge::OscType type) const;
 void fillDeviceConfig(oscforge_DeviceConfig* output) const;
 void fillWifiConfig(oscforge_WifiConfig* output, bool includeSensitive) const;
 void applyDeviceConfig(const oscforge_DeviceConfig& input);
 void applyWifiConfig(const oscforge_WifiConfig& input);

 Stream* serial_ = nullptr;
 WiFiUDP udp_;
 std::unique_ptr<WiFiServer> oscQueryServer_;
 std::vector<uint8_t> receiveBuffer_;
 std::vector<OscNode> nodes_;
 oscforge_IoConfig ioConfig_ = oscforge_IoConfig_init_default;
 std::vector<IoRuntime> ioRuntime_;
 OscForge::NetworkConfig config_;
 OscForge::OscIntCallback intReceiveCallback_ = nullptr;
 OscForge::OscFloatCallback floatReceiveCallback_ = nullptr;
 OscForge::OscStringCallback stringReceiveCallback_ = nullptr;
 OscForge::OscBoolCallback boolReceiveCallback_ = nullptr;
 OscForge::OscVector3Callback vector3ReceiveCallback_ = nullptr;
 OperationMode mode_ = OperationMode::Standalone;
 std::shared_ptr<oscforge::OscQueryDiscoveryMailbox> discoveryMailbox_;
 String discoveryKey_;
 IPAddress discoveredTargetIp_;
 uint16_t discoveredTargetPort_ = 0U;
 uint32_t lastPingMs_ = 0U;
 uint32_t lastWifiAttemptMs_ = 0U;
 uint32_t lastDiscoveryMs_ = 0U;
 uint32_t nextSequence_ = 1U;
 uint32_t firmwareVersion_ = 1U;
 bool synced_ = false;
 bool filesystemMounted_ = false;
 bool wifiStarted_ = false;
 bool wifiConnected_ = false;
 bool udpInitialized_ = false;
 bool mdnsInitialized_ = false;
 bool networkConfigDirty_ = true;
 static constexpr uint32_t kModeTimeoutMs = 3000U;
 static constexpr uint32_t kUsbProtocolVersion = 1U;
 static constexpr uint32_t kWifiRetryMs = 10000U;
 static constexpr uint32_t kDiscoveryRetryMs = 30000U;
 static constexpr uint16_t kOscQueryHttpPort = 80U;
 static constexpr const char* kConfigPath = "/oscforge.cfg";
 static constexpr const char* kIoConfigPath = "/oscforge_io.pb";
 static constexpr uint32_t kIoSchemaVersion = 1U;
 static constexpr uint32_t kAnalogIoSchemaVersion = 2U;
 static constexpr uint32_t kRotaryIoSchemaVersion = 3U;
 static constexpr uint32_t kIoMaxTimingMs = 60000U;
};
