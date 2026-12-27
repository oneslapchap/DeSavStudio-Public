using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using GameFactory.Core;
using GameFactory.Library;

namespace GameFactory.Repositories;

// Export-only artwork. No model text, file path or external resource enters the SVG.
internal static class PlaytestIdentity
{
    internal static string Title(GameVersion version)
    {
        var title = Regex.Replace(GameArchive.Title(version).Normalize(), @"[^\p{L}\p{M}\p{N}.'’–-]+", " ",
            RegexOptions.CultureInvariant | RegexOptions.NonBacktracking).Trim(' ', '.', '-', '–', '\'', '’');
        return title.Any(char.IsLetterOrDigit) ? title : "DeSav Game";
    }

    internal static string MacTitle(GameVersion version)
    {
        // Godot also uses this value as the signed executable and .pck path.
        // Names with combining forms were not reliably verifiable after a
        // ZIP round trip. Keep Unicode in the game and on both phone targets.
        var text = Title(version).Normalize(NormalizationForm.FormD);
        var plain = Regex.Replace(text, @"\p{M}+", "", RegexOptions.NonBacktracking);
        plain = Regex.Replace(plain, "[^A-Za-z0-9.-]+", " ", RegexOptions.NonBacktracking).Trim(' ', '.', '-');
        if (plain.Length != 0) return plain;
        var id = SHA256.HashData(Encoding.UTF8.GetBytes(version.GameId));
        return $"DeSav Game {Convert.ToHexString(id.AsSpan(0, 3))}";
    }

    private static string Subject(GameVersion version)
    {
        if (PrototypeGame.IsId(version.GameId))
        {
            var game = PrototypeGame.Read(version.Manifest);
            return game.Dimension == "3d" && game.Design.Mechanic == "harvest" ? "dive" : game.Design.Mechanic;
        }
        if (OriginalGame.IsId(version.GameId)) return OriginalGame.Read(version.Manifest).Design.Goal;
        return version.GameId switch
        {
            "tidal-post" => "sail", "clockwork-rain" => "clockwork", "lantern-relay" => "relay",
            _ => "harvest"
        };
    }

    internal static void AddIcons(GameVersion version, IDictionary<string, byte[]> files, bool adaptive) =>
        AddIcons(Subject(version), version.GameId, files, adaptive);

    internal static void AddIcons(string subject, string id, IDictionary<string, byte[]> files, bool adaptive)
    {
        // The game ID is stable across versions. A new course or a title
        // change should not give the app an unfamiliar home screen icon.
        var key = SHA256.HashData(Encoding.UTF8.GetBytes(id));
        var (zenith, horizon) = (key[0] % 8) switch
        {
            0 => ("14295a", "94c3e3"), 1 => ("1a5265", "77e5cb"),
            2 => ("422e76", "ff9978"), 3 => ("251745", "948fff"),
            4 => ("103149", "55bdb2"), 5 => ("492143", "ef6e75"),
            6 => ("353870", "f9be72"), _ => ("0c294d", "3caed0")
        };
        var sunX = 77 + key[1] % 21;
        var sunY = 31 + key[2] % 25;
        var sky = FormattableString.Invariant($"""
            <defs><linearGradient id="sky" x2="0" y2="1">
              <stop stop-color="#{zenith}"/><stop offset="1" stop-color="#{horizon}"/>
            </linearGradient></defs>
            <rect width="128" height="128" fill="url(#sky)"/>
            <circle cx="{sunX}" cy="{sunY}" r="29" fill="#ffe1a6" opacity=".14"/>
            <circle cx="{sunX}" cy="{sunY}" r="23" fill="#ffe1a6" opacity=".23"/>
            <circle cx="{sunX}" cy="{sunY}" r="17" fill="#ffe6aa"/>
            <path d="M0 74L19 51 24 61 32 53 53 75 78 64 92 70 115 42 128 59V128H0Z" fill="#101943" opacity=".49"/>
            <path d="M0 88Q58 60 128 88V128H0Z" fill="#091833" opacity=".61"/>
            <path d="M24 24L26 30 32 32 26 34 24 40 22 34 16 32 22 30ZM108 71L110 75 114 77 110 79 108 83 106 79 102 77 106 75Z" fill="#fff9dc"/>
            <circle cx="{38 + key[3] % 20}" cy="18" r="1.8" fill="#ffffff"/>
            """);
        var picture = Paint + Mark(subject);
        files.Add("playtest.svg", Svg(1024, sky + picture));
        if (!adaptive) return;

        // Android crops individual layers according to the launcher mask.
        // Keep the entire subject inside the central 66 of 108 dp.
        files.Add("sky.svg", Svg(432, sky));
        const string transform = "translate(64 64) scale(.66) translate(-64 -64)";
        files.Add("mark.svg", Svg(432, Paint +
            $"<g transform=\"{transform}\">" + Mark(subject) + "</g>"));
        files.Add("mono.svg", Svg(432, $"""
            <path transform="{transform}" stroke="#fff" stroke-width="7" stroke-linejoin="round"
              stroke-linecap="round" fill="none" d="{Outline(subject)}"/>
            """));
    }

    // Themed launchers use alpha alone. Draw deliberate negative space
    // instead of flattening multiple overlapping colors to one solid blob.
    private static string Outline(string subject) => subject switch
    {
        "sail" => "M62 15V70L103 62Q97 40 62 30M47 36L22 69H47ZM14 83Q58 91 113 76L100 92M18 98Q31 90 55 100T108 99",
        "race" => "M18 87V65L30 59 40 38H88L98 59 110 65V87ZM30 59H98M28 71L42 75M100 71L86 75M26 88V98M102 88V98",
        "expedition" => "M65 19A45 45 0 1 0 66 19ZM37 91L54 54 91 37 74 74ZM54 54L74 74",
        "workshop" => "M28 28H100V100H28ZM45 17V28M64 17V28M83 17V28M45 100V111M64 100V111M83 100V111M17 45H28M17 64H28M17 83H28M100 45H111M100 64H111M100 83H111M70 45L51 64H77L58 83",
        "glide" => "M14 62L107 23 79 101 40 75ZM40 75L107 23M37 89L23 101",
        "city" => "M19 78V49H38V29H66V52H82V41H102V66M51 46V66M15 94Q59 76 111 78Q70 91 58 108",
        "dive" => "M16 66Q46 25 86 65Q46 106 16 66ZM79 60L108 38V91L79 70M48 49Q39 65 48 81M33 62V66M26 31L26 34",
        "duel" => "M64 15L106 33 99 72Q95 90 64 110Q33 90 29 72L22 33ZM64 35V86M46 69H82",
        "deflect" => "M64 15L106 33 99 72Q95 90 64 110Q33 90 29 72L22 33ZM64 37L74 53 85 60 74 67 64 83 54 67 43 60 54 53Z",
        "orbit" => "M33 72A35 35 0 1 1 99 57M47 95Q78 111 95 78M18 64Q-8 108 79 74Q143 48 98 44",
        "stack" or "deliver" => "M18 38L64 17 110 38 64 59ZM18 64L64 85 110 64M18 89L64 110 110 89",
        "sling" => "M23 33L50 75 40 106M50 75L95 61M23 33L53 64 95 61M85 17A14 14 0 1 0 86 17Z",
        "switch" => "M28 70L60 23 75 35Q67 54 85 62L110 77V90Q90 104 62 92L19 80ZM69 49L61 56M79 61L72 68M18 47H30",
        "echo" => "M30 30Q-2 64 30 98M98 30Q130 64 98 98M42 43Q24 64 42 85M86 43Q104 64 86 85M64 37L80 64 64 91 48 64Z",
        "harvest" => "M64 46Q109 29 104 70Q100 111 75 108L64 104 53 108Q30 110 24 70Q21 27 64 46ZM64 44L51 22M74 32Q78 18 98 18Q94 29 74 32ZM40 71Q40 59 48 58",
        "relay" => "M20 48L52 30H76L108 48ZM53 30V23Q64 8 75 23V30M34 48L42 99H86L94 48M31 104H97M65 61Q47 85 64 86Q81 85 65 61Z",
        "clockwork" => "M64 23A41 41 0 1 0 65 23ZM64 14V23M64 105V114M14 64H23M105 64H114M64 40Q98 85 64 85Q30 85 64 40Z",
        "escape" => "M24 65V23H105V72M47 22V72H79V48H66M24 88V104H105V92M78 77V105M34 82V88",
        "paint" => "M17 27H91V58H17ZM91 42H107V66L62 76V105M31 71Q12 93 31 94Q50 93 31 71Z",
        _ => "M15 52L39 25H89L113 52 64 106ZM15 52H113M39 52L64 25 89 52 64 106Z"
    };

    private static byte[] Svg(int size, string body) => Encoding.UTF8.GetBytes(FormattableString.Invariant(
        $"<svg xmlns=\"http://www.w3.org/2000/svg\" width=\"{size}\" height=\"{size}\" viewBox=\"0 0 128 128\">{body}</svg>"));

    private const string Paint = """
        <defs>
          <linearGradient id="gold" x2="0" y2="1"><stop stop-color="#fff5aa"/><stop offset=".46" stop-color="#ffbc47"/><stop offset="1" stop-color="#ed5727"/></linearGradient>
          <linearGradient id="light" x2="0" y2="1"><stop stop-color="#ffffff"/><stop offset="1" stop-color="#ffdf9d"/></linearGradient>
          <linearGradient id="ice" x2=".6" y2="1"><stop stop-color="#eafffb"/><stop offset=".5" stop-color="#58e8ea"/><stop offset="1" stop-color="#008ac8"/></linearGradient>
        </defs>
        """;

    // Large, contrasting silhouettes remain legible on a small launcher.
    private static string Mark(string subject) => subject switch
    {
        "sail" => """
            <path d="M60 16H65V88H60Z" fill="#382135"/>
            <path d="M63 15Q74 9 88 20Q75 18 63 25Z" fill="#ff572c"/>
            <path d="M57 24Q52 53 57 75L17 78Q45 57 57 24Z" fill="url(#light)"/>
            <path d="M28 75Q46 60 54 41L45 73Z" fill="#efa85a"/>
            <path d="M66 26Q103 44 106 73Q83 68 66 77Q76 51 66 26Z" fill="#7b3325" stroke="#382135" stroke-width="2"/>
            <path d="M65 23Q103 40 105 70Q83 65 65 74Q75 50 65 23Z" fill="url(#light)"/>
            <path d="M69 30Q95 45 97 66L88 65Q89 46 69 30Z" fill="url(#gold)"/>
            <path d="M77 46L80 51 86 53 80 55 77 61 75 55 70 53 75 51Z" fill="#ba4631"/>
            <path d="M12 80Q56 86 114 73L91 101 38 104Z" fill="#061b35"/>
            <path d="M13 80Q59 85 115 73L109 80Q74 90 21 86Z" fill="url(#gold)"/>
            <path d="M11 96Q27 84 54 95T112 89Q91 112 57 105T11 96Z" fill="url(#ice)"/>
            <path d="M20 93Q34 87 56 94T104 93Q83 108 54 98T20 93Z" fill="#f3ffff"/>
            <path d="M42 110Q60 106 83 112Q64 117 42 110Z" fill="#43bdd9"/>
            """,
        "race" => """
            <path d="M12 69L22 61 35 40Q64 30 93 40L106 61 116 69 112 101H93L89 94H39L35 101H16Z" fill="#091b32"/>
            <path d="M13 69L26 61 37 40Q64 33 91 40L102 61 115 69 112 88H16Z" fill="url(#gold)"/>
            <path d="M31 60L41 44Q64 39 87 44L97 60Z" fill="#162844"/>
            <path d="M43 45L61 43 50 58H34Z" fill="#469ac4"/>
            <path d="M59 64H69L74 79H54Z" fill="#fbf8dc"/>
            <path d="M16 68L38 71 45 78 22 76ZM112 68L90 71 83 78 106 76Z" fill="#ffffff"/>
            <path d="M34 79H94L89 91H39Z" fill="#122039"/>
            <path d="M52 84H76" stroke="#58e8ea" stroke-width="3"/>
            <path d="M41 100L23 113H10L35 100ZM87 100L105 113H118L93 100Z" fill="#fff7ca"/>
            """,
        "glide" => """
            <path d="M11 68L106 25 81 108 51 83 34 98 37 77Z" fill="#081b3c"/>
            <path d="M10 62L107 21 43 76Z" fill="url(#light)"/>
            <path d="M43 76L107 21 39 93Z" fill="#1c86b8"/>
            <path d="M39 93L52 72 65 76Z" fill="#6fe8ec"/>
            <path d="M49 73L107 21 79 102Z" fill="url(#gold)"/>
            <path d="M49 73L107 21 65 84Z" fill="#fff2b0"/>
            <path d="M18 98L31 84M51 111L62 99" stroke="#97f5ff" stroke-width="4" stroke-linecap="round"/>
            """,
        "workshop" => """
            <path d="M44 17V111M64 17V111M84 17V111M17 44H111M17 64H111M17 84H111" stroke="#ffdc8c" stroke-width="9" stroke-linecap="round"/>
            <rect x="25" y="25" width="78" height="78" rx="14" fill="#0c1a34"/>
            <rect x="29" y="29" width="70" height="70" rx="11" fill="url(#ice)"/>
            <rect x="37" y="37" width="54" height="54" rx="6" fill="#123255"/>
            <path d="M63 42H80L65 61H82L51 89 59 69H46Z" fill="url(#gold)"/>
            """,
        "city" => """
            <path d="M18 86V54H38V33H53V16H59V32H67V48H78V39H99V66H109V90H18Z" fill="#112042" stroke="#46bfdc" stroke-width="3"/>
            <path d="M48 38H57V74H48ZM82 48H93V55H82ZM82 62H93V69H82ZM25 62H33V76H25Z" fill="url(#gold)"/>
            <path d="M12 93Q51 72 115 75Q61 86 37 112L17 102Z" fill="url(#ice)"/>
            <path d="M113 79Q65 94 55 109L98 98Z" fill="#ffa356"/>
            """,
        "dive" => """
            <path d="M81 63L108 35Q102 61 111 88L83 75Z" fill="url(#gold)"/>
            <path d="M40 43Q60 26 79 38L76 54Z" fill="#ff9139"/>
            <path d="M14 66Q46 24 94 65Q55 110 14 66Z" fill="url(#gold)" stroke="#123252" stroke-width="2.5"/>
            <path d="M49 47Q35 63 51 85L62 83Q51 65 62 47ZM76 54Q70 64 76 79L82 74Q78 64 83 59Z" fill="#fff6e2"/>
            <circle cx="32" cy="63" r="5" fill="#112443"/><circle cx="33" cy="61" r="2" fill="white"/>
            <path d="M25 92Q54 98 97 92Q65 116 25 92Z" fill="url(#ice)"/>
            <g stroke="#c1fbff" stroke-width="3" fill="none"><circle cx="21" cy="45" r="4"/><circle cx="30" cy="28" r="7"/></g>
            """,
        "orbit" => """
            <circle cx="64" cy="64" r="39" fill="#13204b" stroke="#17233b" stroke-width="4"/>
            <circle cx="64" cy="61" r="38" fill="url(#gold)"/>
            <path d="M33 43Q61 59 98 46Q79 67 31 51ZM27 70Q58 87 100 66Q95 86 41 90Z" fill="#d04a3f" opacity=".73"/>
            <path d="M22 66Q-16 108 76 78Q137 55 100 44Q118 55 75 69Q6 91 22 66Z" fill="#0b183c"/>
            <path d="M22 65Q-13 104 76 74Q137 51 100 42Q117 51 75 65Q6 87 22 65Z" fill="url(#ice)"/>
            """,
        "expedition" => """
            <circle cx="64" cy="64" r="44" fill="#091e3c" stroke="#ffce76" stroke-width="6"/>
            <circle cx="64" cy="64" r="36" fill="#175078" stroke="#268ab3" stroke-width="2"/>
            <path d="M25 64L57 56 64 25 72 56 103 64 72 72 64 103 56 72Z" fill="#4aadc2"/>
            <path d="M28 103L53 55 100 25 75 73Z" fill="#0b2a46"/>
            <path d="M25 100L53 53 73 73Z" fill="#fff5c3"/>
            <path d="M25 100L64 63 73 73Z" fill="#e2a35a"/>
            <path d="M53 53L101 24 73 73Z" fill="url(#gold)"/>
            <path d="M64 63L101 24 73 73Z" fill="#df4422"/>
            <circle cx="64" cy="63" r="8" fill="#101d32" stroke="#ffe2a3" stroke-width="4"/>
            """,
        "duel" or "deflect" => """
            <path d="M64 12L109 32 102 76Q96 95 64 115Q32 95 26 76L19 32Z" fill="#071b37"/>
            <path d="M64 14L106 33 99 72Q95 90 64 110Q33 90 29 72L22 33Z" fill="url(#gold)"/>
            <path d="M64 24L97 39 92 70Q88 83 64 100Q40 83 36 70L31 39Z" fill="#153157"/>
            <path d="M64 24L31 39 36 70Q40 83 64 100Z" fill="#225684"/>
            """ + (subject == "duel" ? """
            <path d="M64 27L73 41 70 72H58L55 41Z" fill="url(#light)"/>
            <path d="M64 27L73 41 70 72H64Z" fill="#8bcfe5"/>
            <path d="M46 66H82L85 74H68V89H60V74H43Z" fill="url(#gold)"/>
            """ : """
            <path d="M64 30L72 53 90 60 72 67 64 90 56 67 38 60 56 53Z" fill="url(#ice)"/>
            <path d="M64 48L72 60 64 72 56 60Z" fill="white"/>
            """),
        "stack" or "deliver" => """
            <path d="M14 78L64 55 114 78 114 89 64 113 14 89Z" fill="#091d3f"/>
            <path d="M14 75L64 52 114 75 64 99Z" fill="#39acc7"/>
            <path d="M14 60L64 36 114 60 114 70 64 94 14 70Z" fill="#08365a"/>
            <path d="M14 57L64 33 114 57 64 81Z" fill="url(#ice)"/>
            <path d="M17 40L64 16 111 40V51L64 74 17 51Z" fill="#e96a31"/>
            <path d="M17 40L64 16 111 40 64 63Z" fill="url(#gold)"/>
            <path d="M17 40L64 63V74L17 51Z" fill="#982d39"/>
            <path d="M43 40L64 30 85 40 64 50Z" fill="#fff6cd"/>
            """,
        "sling" => """
            <path d="M22 39L52 76 42 110M52 76L92 62" fill="none" stroke="#2b1322" stroke-width="19" stroke-linecap="round"/>
            <path d="M22 36L52 74 42 106M52 74L92 59" fill="none" stroke="#ffb751" stroke-width="12" stroke-linecap="round"/>
            <path d="M22 36Q43 95 92 59" fill="none" stroke="#d55029" stroke-width="5"/>
            <path d="M55 61L72 28 88 43Z" fill="url(#ice)"/>
            <circle cx="84" cy="33" r="17" fill="url(#light)"/><circle cx="82" cy="31" r="12" fill="url(#gold)"/>
            <circle cx="78" cy="27" r="5" fill="#fffbe7"/>
            """,
        "switch" => """
            <path d="M16 49H47M25 59H51M10 69H43" stroke="#bafcfd" stroke-linecap="round" stroke-width="5"/>
            <path d="M35 64L64 25 79 36Q65 52 83 63L112 78Q119 93 98 101H67L20 78Z" fill="#0c1c37" stroke="#091b39" stroke-width="5"/>
            <path d="M29 60L61 21 78 35Q67 54 84 60L111 75 113 83Q83 94 63 84L20 72Z" fill="url(#gold)"/>
            <path d="M25 66L41 49 61 85 18 74Z" fill="#ed6333"/>
            <path d="M21 71L61 82Q84 92 113 81L111 90Q87 103 62 91L18 79Z" fill="url(#light)"/>
            <path d="M66 58L72 48M73 63L81 53M82 68L90 59" stroke="#fffeef" stroke-width="5" stroke-linecap="round"/>
            """,
        "echo" => """
            <path d="M30 30Q-2 64 30 98M98 30Q130 64 98 98" fill="none" stroke="#64e0e0" stroke-width="8" stroke-linecap="round"/>
            <path d="M42 43Q24 64 42 85M86 43Q104 64 86 85" fill="none" stroke="#fff4cc" stroke-width="9" stroke-linecap="round"/>
            <path d="M64 25L81 64 64 103 47 64Z" fill="url(#gold)"/>
            <path d="M64 25V67L47 64Z" fill="#fffbee"/>
            """,
        "harvest" => """
            <path d="M62 50Q64 29 53 22" fill="none" stroke="#481a36" stroke-width="8" stroke-linecap="round"/>
            <path d="M62 40Q65 9 102 18Q93 46 62 40Z" fill="#99ed90"/>
            <path d="M63 40L94 21Q87 42 63 40Z" fill="#11a389"/>
            <path d="M64 46Q109 29 104 70Q100 111 75 108L64 104 53 108Q30 110 24 70Q21 27 64 46Z" fill="url(#gold)" stroke="#251939" stroke-width="4"/>
            <path d="M34 66Q36 49 53 52" stroke="white" fill="none" stroke-width="8" stroke-linecap="round"/>
            <path d="M38 81Q74 97 98 64Q91 112 64 98Q45 109 38 81Z" fill="#db4233"/>
            """,
        "relay" => """
            <path d="M53 39V26A11 11 0 0 1 75 26V39" stroke="#ffd889" stroke-width="6" fill="none"/>
            <path d="M20 50L50 30H78L108 50 96 53 89 98 98 108H30L39 98 32 53Z" fill="#091933"/>
            <path d="M22 45L50 27H78L106 45Z" fill="url(#gold)"/>
            <path d="M41 54H86L81 94H46Z" fill="url(#gold)"/>
            <path d="M64 57Q82 77 63 91Q45 80 64 57Z" fill="#fffbe4"/>
            <path d="M32 102H96" stroke="#f59d43" stroke-width="5"/>
            """,
        "clockwork" => """
            <circle cx="64" cy="64" r="42" stroke="#faac43" stroke-width="15" stroke-dasharray="14 12.4" fill="none"/>
            <circle cx="64" cy="64" r="37" fill="#0d2947" stroke="#ffe4a0" stroke-width="8"/>
            <path d="M64 32Q102 87 64 89Q26 87 64 32Z" fill="url(#ice)"/>
            <ellipse cx="57" cy="68" rx="4" ry="7" fill="#ffffff"/>
            """,
        "escape" => """
            <path d="M24 65V23H105V72M47 22V72H79V48H66M24 88V104H105V92M78 77V105" fill="none" stroke="#081a38" stroke-width="16" stroke-linecap="round"/>
            <path d="M24 65V23H105V72M47 22V72H79V48H66M24 88V104H105V92M78 77V105" fill="none" stroke="#ffe4a7" stroke-width="9" stroke-linecap="round"/>
            <circle cx="34" cy="82" r="9" fill="#ff803b"/>
            """,
        "paint" => """
            <path d="M84 55V67L62 76V105" fill="none" stroke="#081a36" stroke-width="15" stroke-linecap="round"/>
            <path d="M88 41H105V63L62 76V105" fill="none" stroke="#ffe2a4" stroke-width="7" stroke-linecap="round"/>
            <rect x="17" y="23" width="77" height="40" rx="12" fill="url(#gold)" stroke="#0c2142" stroke-width="3"/>
            <path d="M30 34H69" stroke="white" stroke-width="6" stroke-linecap="round"/>
            <path d="M34 61Q52 89 34 90Q16 89 34 61Z" fill="url(#ice)"/>
            """,
        _ => """
            <path d="M15 54L39 25H89L113 54 64 111Z" fill="#0d2147" stroke="#0d2147" stroke-width="5"/>
            <path d="M15 52L39 25H89L113 52 64 106Z" fill="url(#ice)"/>
            <path d="M15 52H43L64 106ZM113 52H85L64 106Z" fill="#1085bb"/>
            <path d="M15 52L39 25 43 52 64 25 85 52 89 25 113 52Z" fill="#eafffb"/>
            """
    };
}
