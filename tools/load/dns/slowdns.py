# A DNS forwarder in front of Docker's embedded DNS (127.0.0.11) that holds SLOW_SHARE of the queries for DELAY seconds,
# longer than nginx's resolver_timeout: Docker's DNS on a busy machine, on demand.
import os, random, socket, threading, time
upstream, delay, share = ("127.0.0.11", 53), float(os.environ.get("DELAY", "6")), float(os.environ.get("SLOW_SHARE", "0.5"))
server = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
server.bind(("0.0.0.0", 53))
def answer(query, client):
    if random.random() < share:
        time.sleep(delay)
    forward = socket.socket(socket.AF_INET, socket.SOCK_DGRAM)
    forward.settimeout(5)
    forward.sendto(query, upstream)
    try:
        server.sendto(forward.recvfrom(4096)[0], client)
    except socket.timeout:
        pass
while True:
    query, client = server.recvfrom(4096)
    threading.Thread(target=answer, args=(query, client), daemon=True).start()
