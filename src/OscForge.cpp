#include "OscForge.h"

#include "OscForgeImpl.h"

OscForge::OscForge() : impl_(new OscForgeImpl()) {}

OscForge::~OscForge() = default;

void OscForge::begin(Stream& serial) {
  if (impl_) {
    impl_->begin(serial);
  }
}

void OscForge::update() {
  if (impl_) {
    impl_->update();
  }
}

void OscForge::addNode(const char* oscPath, OscType type, const char* description) {
  if (impl_) {
    impl_->addNode(oscPath, type, description);
  }
}

bool OscForge::send(const char* oscPath, int32_t value) {
  return impl_ ? impl_->send(oscPath, value) : false;
}

bool OscForge::send(const char* oscPath, float value) {
  return impl_ ? impl_->send(oscPath, value) : false;
}

bool OscForge::send(const char* oscPath, const char* value) {
  return impl_ ? impl_->send(oscPath, value) : false;
}

bool OscForge::send(const char* oscPath, bool value) {
  return impl_ ? impl_->send(oscPath, value) : false;
}

bool OscForge::sendVector3(const char* oscPath, float x, float y, float z) {
  return impl_ ? impl_->sendVector3(oscPath, x, y, z) : false;
}

void OscForge::onReceive(OscIntCallback callback) {
  if (impl_) {
    impl_->onReceive(callback);
  }
}

void OscForge::onReceive(OscFloatCallback callback) {
  if (impl_) {
    impl_->onReceive(callback);
  }
}

void OscForge::onReceive(OscStringCallback callback) {
  if (impl_) {
    impl_->onReceive(callback);
  }
}

void OscForge::onReceive(OscBoolCallback callback) {
  if (impl_) {
    impl_->onReceive(callback);
  }
}

void OscForge::onReceive(OscVector3Callback callback) {
  if (impl_) {
    impl_->onReceive(callback);
  }
}

bool OscForge::processIncomingByte(uint8_t value) {
  return impl_ ? impl_->processIncomingByte(value) : false;
}

bool OscForge::sendSyncRequest(bool requestUsbMode, uint32_t clientVersion) {
  return impl_ ? impl_->sendSyncRequest(requestUsbMode, clientVersion) : false;
}

bool OscForge::sendPing() {
  return impl_ ? impl_->sendPing() : false;
}

bool OscForge::loadConfig() {
  return impl_ ? impl_->loadConfig() : false;
}

bool OscForge::saveConfig() {
  return impl_ ? impl_->saveConfig() : false;
}

void OscForge::setNetworkConfig(const NetworkConfig& config) {
  if (impl_) {
    impl_->setNetworkConfig(config);
  }
}

OscForge::NetworkConfig OscForge::networkConfig() const {
  return impl_ ? impl_->networkConfig() : NetworkConfig{};
}

OscForge::OperationMode OscForge::mode() const {
  return impl_ ? static_cast<OscForge::OperationMode>(impl_->mode()) : OperationMode::Standalone;
}

bool OscForge::isUsbDirectMode() const {
  return impl_ ? impl_->isUsbDirectMode() : false;
}
