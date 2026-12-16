import XCTest
@testable import DockHubCore

/// Windows karsiligi: tests/CustomDock.Tests/HomeAssistantDataTests.cs.
final class HomeAssistantDataTests: XCTestCase {
    let states = Data("""
    [{"entity_id":"light.living_room","state":"on","attributes":{"friendly_name":"Living room","brightness":180}},
     {"entity_id":"sensor.outside","state":"7.46","attributes":{"friendly_name":"Outside","unit_of_measurement":"°C","device_class":"temperature"}},
     {"entity_id":"scene.movie","state":"2026-12-15T20:00:00+00:00","attributes":{"friendly_name":"Movie night"}},
     {"entity_id":"zone.home","state":"0","attributes":{"friendly_name":"Home"}},
     {"entity_id":"update.core","state":"off","attributes":{}}]
    """.utf8)

    func testStatesAreReadAndSortedByName() {
        let list = HomeAssistantData.parseStates(states)
        XCTAssertEqual(list.map(\.name), ["Home", "Living room", "Movie night", "Outside", "update.core"])
        let outside = list.first { $0.id == "sensor.outside" }!
        XCTAssertEqual(outside.unit, "°C")
        XCTAssertEqual(outside.deviceClass, "temperature")
        XCTAssertEqual(outside.domain, "sensor")
        XCTAssertNil(HomeAssistantData.parseState(Data(#"{"message":"Entity not found."}"#.utf8)))
        XCTAssertEqual(HomeAssistantData.parseState(Data(#"{"entity_id":"switch.fan","state":"on","attributes":{}}"#.utf8))?.state, "on")
    }

    func testEntitiesLandInGroups() {
        XCTAssertEqual(HomeAssistantData.group("light.kitchen"), .control)
        XCTAssertEqual(HomeAssistantData.group("lock.door"), .control)
        XCTAssertEqual(HomeAssistantData.group("scene.movie"), .scene)
        XCTAssertEqual(HomeAssistantData.group("script.good_night"), .scene)
        XCTAssertEqual(HomeAssistantData.group("binary_sensor.door"), .sensor)
        XCTAssertEqual(HomeAssistantData.group("update.core"), .other)
        XCTAssertEqual(HomeAssistantData.group("nodot"), .other)
        XCTAssertTrue(HomeAssistantData.canTap("scene.movie"))
        XCTAssertFalse(HomeAssistantData.canTap("sensor.outside"))
    }

    func testAddressesAreCleanedUp() {
        XCTAssertEqual(HomeAssistantData.normalizeURL("homeassistant.local:8123"), "http://homeassistant.local:8123")
        XCTAssertEqual(HomeAssistantData.normalizeURL(" https://ha.example.com/ "), "https://ha.example.com")
        XCTAssertEqual(HomeAssistantData.normalizeURL("http://192.168.1.5:8123/api/"), "http://192.168.1.5:8123")
        XCTAssertEqual(HomeAssistantData.normalizeURL("https://example.com/ha/"), "https://example.com/ha")
        XCTAssertEqual(HomeAssistantData.normalizeURL("ftp://nope"), "")
        XCTAssertEqual(HomeAssistantData.normalizeURL(""), "")
    }

    func testATapCallsTheRightService() {
        func e(_ id: String, _ state: String) -> HaEntity { HaEntity(id: id, name: id, state: state) }
        XCTAssertTrue(HomeAssistantData.tapService(e("light.a", "on")) == ("light", "toggle"))
        XCTAssertTrue(HomeAssistantData.tapService(e("scene.a", "x")) == ("scene", "turn_on"))
        XCTAssertTrue(HomeAssistantData.tapService(e("button.a", "x")) == ("button", "press"))
        XCTAssertTrue(HomeAssistantData.tapService(e("lock.a", "locked")) == ("lock", "unlock"))
        XCTAssertTrue(HomeAssistantData.tapService(e("lock.a", "unlocked")) == ("lock", "lock"))
        XCTAssertTrue(HomeAssistantData.tapService(e("climate.a", "off")) == ("climate", "turn_on"))
        XCTAssertTrue(HomeAssistantData.tapService(e("vacuum.a", "cleaning")) == ("vacuum", "return_to_base"))
        XCTAssertEqual(String(decoding: HomeAssistantData.serviceBody("light.a"), as: UTF8.self), #"{"entity_id":"light.a"}"#)
        XCTAssertEqual(HomeAssistantData.serviceURL("http://h", "light", "toggle"), "http://h/api/services/light/toggle")
        XCTAssertEqual(HomeAssistantData.stateURL("http://h", "sensor.a"), "http://h/api/states/sensor.a")
    }

    func testValuesReadWithTheirUnit() {
        let en = Locale(identifier: "en_US_POSIX")
        XCTAssertEqual(HomeAssistantData.valueText(HaEntity(id: "sensor.t", name: "t", state: "7.46", unit: "°C"), locale: en), "7.5 °C")
        XCTAssertEqual(HomeAssistantData.valueText(HaEntity(id: "sensor.t", name: "t", state: "21.02", unit: "°C"), locale: en), "21 °C")
        XCTAssertEqual(HomeAssistantData.valueText(HaEntity(id: "sensor.h", name: "h", state: "54", unit: "%"), locale: en), "54%")
        XCTAssertEqual(HomeAssistantData.valueText(HaEntity(id: "light.a", name: "a", state: "on"), locale: en), "on")
        XCTAssertEqual(HomeAssistantData.valueText(HaEntity(id: "sensor.t", name: "t", state: "7.46", unit: "°C"), locale: Locale(identifier: "tr_TR")), "7,5 °C")
        XCTAssertTrue(HomeAssistantData.isActive(HaEntity(id: "cover.a", name: "a", state: "open")))
        XCTAssertFalse(HomeAssistantData.isActive(HaEntity(id: "lock.a", name: "a", state: "locked")))
        XCTAssertTrue(HomeAssistantData.isUnavailable(HaEntity(id: "light.a", name: "a", state: "unavailable")))
    }

    func testTheChooserSkipsInternalEntitiesAndFilters() {
        let all = HomeAssistantData.parseStates(states)
        XCTAssertEqual(HomeAssistantData.choosable(all, filter: "").map(\.id), ["light.living_room", "scene.movie", "sensor.outside"])
        XCTAssertEqual(HomeAssistantData.choosable(all, filter: "movie").map(\.id), ["scene.movie"])
        XCTAssertEqual(HomeAssistantData.choosable(all, filter: "LIGHT.").map(\.id), ["light.living_room"])
    }
}
