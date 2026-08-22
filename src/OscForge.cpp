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
