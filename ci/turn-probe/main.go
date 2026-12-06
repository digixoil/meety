// Command turn-probe checks what LiveKit's embedded TURN relays to. It computes TURN credentials
// with LiveKit's formula from a test key pair (as LiveKit does for a participant), allocates a
// relay and writes one datagram to each peer; a listener mode receives them. Used by
// ci/turn-check.sh only, against a throwaway LiveKit; never against a real deployment.
package main

import (
	"crypto/sha256"
	"flag"
	"fmt"
	"net"
	"os"
	"strings"
	"time"

	"github.com/jxskiss/base62"
	"github.com/pion/turn/v4"
)

func credentials(key, secret, participant string, expiry int64) (string, string) {
	user := base62.EncodeToString([]byte(fmt.Sprintf("%s|%s|%d", key, participant, expiry)))
	sum := sha256.Sum256([]byte(fmt.Sprintf("%s|%s|%d", secret, participant, expiry)))
	return user, base62.EncodeToString(sum[:])
}

func main() {
	listen := flag.String("listen", "", "listener mode: UDP address to print received datagrams from")
	server := flag.String("server", "", "TURN server host:port (UDP)")
	key := flag.String("key", "", "LiveKit API key")
	secret := flag.String("secret", "", "LiveKit API secret")
	participant := flag.String("participant", "PA_turnprobe", "participant id in the credentials")
	ttl := flag.Int("ttl", 300, "seconds until the credentials expire (negative: already expired)")
	peers := flag.String("peers", "", "comma-separated peers to write to")
	wait := flag.Int("wait", 0, "seconds to wait before writing to -later")
	later := flag.String("later", "", "comma-separated peers written after -wait")
	allocations := flag.Int("allocations", 1, "allocations to request (each from its own client)")
	flag.Parse()

	if *listen != "" {
		runListener(*listen)
		return
	}

	expiry := time.Now().Add(time.Duration(*ttl) * time.Second).Unix()
	user, pass := credentials(*key, *secret, *participant, expiry)
	var relays []net.PacketConn
	for i := 1; i <= *allocations; i++ {
		relay, err := allocate(*server, user, pass)
		if err != nil {
			fmt.Printf("allocation %d: refused (%v)\n", i, err)
			continue
		}
		fmt.Printf("allocation %d: ok\n", i)
		relays = append(relays, relay)
	}
	if len(relays) == 0 {
		return
	}
	write(relays[0], *peers)
	if *wait > 0 {
		time.Sleep(time.Duration(*wait) * time.Second)
		fmt.Printf("credentials expired: %v\n", time.Now().Unix() > expiry)
		write(relays[0], *later)
	}
	time.Sleep(time.Second)
}

func allocate(server, user, pass string) (net.PacketConn, error) {
	conn, err := net.ListenPacket("udp4", "0.0.0.0:0")
	if err != nil {
		return nil, err
	}
	client, err := turn.NewClient(&turn.ClientConfig{STUNServerAddr: server, TURNServerAddr: server, Conn: conn, Username: user, Password: pass, Realm: "livekit"})
	if err != nil {
		return nil, err
	}
	if err := client.Listen(); err != nil {
		return nil, err
	}
	return client.Allocate()
}

func write(relay net.PacketConn, list string) {
	for _, peer := range strings.Split(list, ",") {
		if peer == "" {
			continue
		}
		addr, err := net.ResolveUDPAddr("udp4", peer)
		if err != nil {
			fmt.Printf("write %s: bad address\n", peer)
			continue
		}
		if _, err := relay.WriteTo([]byte("probe "+peer), addr); err != nil {
			fmt.Printf("write %s: permission refused (%v)\n", peer, err)
		} else {
			fmt.Printf("write %s: sent\n", peer)
		}
	}
}

func runListener(address string) {
	pc, err := net.ListenPacket("udp", address)
	if err != nil {
		fmt.Println("listen:", err)
		os.Exit(1)
	}
	buf := make([]byte, 1500)
	for {
		n, from, err := pc.ReadFrom(buf)
		if err != nil {
			return
		}
		fmt.Printf("received %q from %s\n", buf[:n], from)
	}
}
