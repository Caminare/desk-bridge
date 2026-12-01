/* Prints the C layout of rtcConfiguration so LibDataChannelNative.RtcConfiguration can be checked against it. */
#include <stddef.h>
#include <stdio.h>
#include <rtc/rtc.h>

#define FIELD(name) printf("  %-24s offset %zu size %zu\n", #name, offsetof(rtcConfiguration, name), sizeof(((rtcConfiguration *)0)->name))

int main(void) {
    printf("rtcConfiguration size %zu\n", sizeof(rtcConfiguration));
    FIELD(iceServers);
    FIELD(iceServersCount);
    FIELD(proxyServer);
    FIELD(bindAddress);
    FIELD(certificateType);
    FIELD(iceTransportPolicy);
    FIELD(enableIceTcp);
    FIELD(enableIceUdpMux);
    FIELD(disableAutoNegotiation);
    FIELD(forceMediaTransport);
    FIELD(portRangeBegin);
    FIELD(portRangeEnd);
    FIELD(mtu);
    FIELD(maxMessageSize);
    return 0;
}
