import java.io.BufferedReader;
import java.io.InputStreamReader;
import java.nio.charset.StandardCharsets;
import java.util.Base64;
import java.util.regex.Pattern;
import java.util.regex.PatternSyntaxException;

class BiglyBtRegex {
    public static void main(String[] args) throws Exception {
        var input = new BufferedReader(new InputStreamReader(System.in, StandardCharsets.US_ASCII));
        var decoder = Base64.getDecoder();
        var encoder = Base64.getEncoder();
        int template = 0;
        try {
            int validationCount = Integer.parseInt(input.readLine());
            if (validationCount > 0) {
                var counts = new StringBuilder();
                for (template = 1; template <= validationCount; template++) {
                    var pattern = Pattern.compile(readString(input, decoder));
                    counts.append(pattern.matcher("").groupCount()).append('\n');
                }
                System.out.print("ok\n" + counts);
                return;
            }
            var pattern = Pattern.compile(readString(input, decoder));
            var groups = input.readLine().split(",");
            var matcher = pattern.matcher(readString(input, decoder));
            var indices = new int[groups.length];
            for (int i = 0; i < indices.length; i++) {
                indices[i] = Integer.parseInt(groups[i]);
                if (indices[i] < 1 || indices[i] > matcher.groupCount()) {
                    System.out.println("group");
                    return;
                }
            }
            System.out.println("ok");
            for (int match = 0; match < 100 && matcher.find(); match++) {
                var result = new StringBuilder();
                boolean oversized = false;
                for (int index : indices) {
                    String capture = matcher.group(index);
                    if (capture != null && capture.length() > 4096) {
                        oversized = true;
                        break;
                    }
                    if (result.length() > 0) result.append(',');
                    result.append(':');
                    if (capture != null) result.append(encoder.encodeToString(capture.getBytes(StandardCharsets.UTF_8)));
                }
                if (!oversized) System.out.println(result);
            }
        } catch (PatternSyntaxException error) {
            System.out.println("pattern:" + template + ":" + error.getIndex());
        }
    }

    private static String readString(BufferedReader input, Base64.Decoder decoder) throws Exception {
        return new String(decoder.decode(input.readLine()), StandardCharsets.UTF_8);
    }
}
