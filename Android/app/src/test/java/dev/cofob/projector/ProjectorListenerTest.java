package dev.cofob.projector;

import static org.junit.Assert.*;

import java.io.*;
import java.net.*;
import java.nio.charset.StandardCharsets;
import java.util.concurrent.*;
import org.json.JSONObject;
import org.junit.Test;

public class ProjectorListenerTest {
    private static final String ID = new String(new char[32]).replace("\0", "a1");
    private volatile boolean allow;
    private final CountDownLatch open = new CountDownLatch(1);
    private final BlockingQueue<String> requests = new LinkedBlockingQueue<>();

    private final class Events implements ProjectorListener.Events {
        public void listening() { open.countDown(); }
        public void request(ProjectorListener.Link link, String computer, String id, String code) {
            requests.add(computer + "/" + id + "/" + code);
            link.decide(allow);
        }
        public void message(ProjectorListener.Link link, JSONObject message) {}
        public void audio(ProjectorListener.Link link, byte[] block) {}
        public void video(ProjectorListener.Link link, byte[] frame, long sent, long at) {}
        public void scene(ProjectorListener.Link link, byte[] frame, long sent, long at) {}
        public void closed(ProjectorListener.Link link) {}
        public void unavailable() {}
    }

    private static Socket send(String text) throws Exception {
        Socket socket = new Socket("127.0.0.1", ProjectorListener.PORT);
        socket.setSoTimeout(5000);
        ProjectorListener.text(new DataOutputStream(socket.getOutputStream()), text);
        return socket;
    }

    private static String reply(Socket socket) throws Exception {
        DataInputStream in = new DataInputStream(socket.getInputStream());
        byte[] reply = new byte[in.readInt()];
        in.readFully(reply);
        return new String(reply, StandardCharsets.UTF_8);
    }

    /** The reply, or null when the receiver closes the connection. */
    private static String hello(String text) throws Exception {
        try (Socket socket = send(text)) {
            return reply(socket);
        } catch (EOFException | SocketException e) {
            return null;
        } finally {
            Thread.sleep(200); // One pairing at a time.
        }
    }

    @Test public void onlyACompleteHelloAsksToPair() throws Exception {
        try (ProjectorListener listener = new ProjectorListener(ID, 2, new Events())) {
            listener.start();
            assertTrue(open.await(5, TimeUnit.SECONDS));
            String good = "{\"type\":\"hello\",\"v\":3,\"sync\":1,\"id\":\"" + ID + "\",\"code\":\"012345\",\"name\":\"PC\"}";
            assertNull(hello(good.replace("\"v\":3", "\"v\":2")));
            assertNull(hello(good.replace(ID, "short")));
            assertNull(hello(good.replace("012345", "<b>")));
            assertTrue(requests.isEmpty());
            assertEquals("{\"type\":\"denied\"}", hello(good));
            assertEquals("PC/" + ID + "/012345", requests.poll());

            // The paired computer returns while its last connection still looks open.
            allow = true;
            try (Socket first = send(good)) {
                assertTrue(reply(first).contains(ID));
                try (Socket second = send(good)) {
                    assertTrue(reply(second).contains(ID));
                    assertEquals(-1, first.getInputStream().read());
                }
            }
        }
    }
}
