using System.Text;

namespace Caxadia.Seed;

// The vocabulary of generated text: common English words plus their simple inflections (a few thousand distinct
// tokens). Words are drawn with a Zipf-like skew, so searches have both very common and rare words to look for.
public static class Words
{
    private const string Base = """
        time year people way day man thing woman life child world school state family student group country problem
        hand part place case week company system program question work government number night point home water room
        mother area money story fact month lot right study book eye job word business issue side kind head house service
        friend father power hour game line end member law car city community name president team minute idea kid body
        information back parent face others level office door health person art war history party result change morning
        reason research girl guy moment air teacher force education foot boy age policy process music market sense nation
        plan college interest death experience effect class control care field development role effort rate heart drug
        show leader light voice wife police mind price report decision son view relationship town road arm difference
        value building action model season society tax director position player record paper space ground form event
        official matter center couple site project activity star table need court oil situation cost industry figure
        street image phone data picture practice piece land product doctor wall patient worker news test movie north love
        support technology step baby computer type attention film tree source organization hair window evidence population
        site garden river bridge mountain island forest ocean valley desert weather winter summer spring autumn storm cloud
        rain snow wind sun moon planet rocket engine signal network server browser keyboard screen camera battery cable
        router socket packet kernel compiler library framework module function variable pointer thread process memory
        cache index query schema table column migration backup cluster replica container image volume secret token key
        coffee tea bread cheese apple orange lemon garlic pepper tomato potato onion carrot salad soup pasta noodle rice
        bicycle train station airport ticket journey travel holiday hotel beach harbor castle museum gallery theater
        concert festival guitar piano violin drum song album lyric poem novel chapter author editor reader publisher
        article essay review draft outline summary note letter message thread reply quote mention follower comment
        photo sketch painting canvas color shadow texture pattern shape circle square triangle line curve angle
        chess puzzle riddle question answer lesson lecture seminar workshop meeting agenda deadline milestone release
        bug feature patch issue ticket sprint roadmap launch metric dashboard report chart graph trend forecast budget
        invoice payment account balance profit loss revenue growth customer client partner vendor contract license
        open close start stop build break make take give find keep hold bring begin seem help talk turn show hear play
        run move live believe happen write provide sit stand lose pay meet include continue set learn lead understand
        watch follow create speak read allow add spend grow offer remember love consider appear buy wait serve die send
        expect stay fall cut reach kill remain suggest raise pass sell require decide return explain hope develop carry
        drive walk wonder share deploy compile refactor review merge ship test debug measure tune index search scale
        good new first last long great little own other old right big high different small large next early young
        important few public bad same able late hard major better economic strong possible whole free military true
        federal international full special easy clear recent certain personal open red difficult available likely short
        single medical current wrong private past foreign fine common poor natural significant similar hot dead central
        happy serious ready simple left physical general environmental financial blue democratic dark various entire close
        legal religious cold final main green nice huge popular traditional cultural quiet bright gentle brave calm
        clever curious eager fancy fierce gentle glad grumpy jolly kind lively mighty nervous proud silly witty zealous
        quick slow rapid steady sudden early late daily weekly monthly yearly modern ancient rural urban coastal northern
        southern eastern western local global digital analog mobile remote shared secure stable fragile robust elegant
        """;

    public static readonly string[] All = Build();

    private static string[] Build()
    {
        var words = new List<string>();
        var seen = new HashSet<string>();
        foreach (var word in Base.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries))
        {
            if (!seen.Add(word)) continue;
            words.Add(word);
        }
        // Inflections make the vocabulary larger and give searches prefix families (build, builds, building).
        var forms = new List<string>();
        foreach (var word in words)
        {
            foreach (var form in new[] { word + "s", word + "ing", word.EndsWith('e') ? word + "d" : word + "ed", word + "er" })
                if (seen.Add(form)) forms.Add(form);
        }
        // Base words first, so the Zipf head is made of real words.
        return [.. words, .. forms];
    }

    // A word index with a Zipf-like skew: the first few words are very common, the tail is rare.
    public static string Pick(Random random) => All[(int)(All.Length * Math.Pow(random.NextDouble(), 3.0))];

    public static string Sentence(Random random, int min, int max)
    {
        var count = random.Next(min, max + 1);
        var text = new StringBuilder();
        for (var i = 0; i < count; i++)
        {
            var word = Pick(random);
            if (i == 0) word = char.ToUpperInvariant(word[0]) + word[1..];
            if (i > 0) text.Append(' ');
            text.Append(word);
        }
        text.Append(random.Next(10) == 0 ? '?' : '.');
        return text.ToString();
    }

    public static string Title(Random random)
    {
        var count = random.Next(3, 7);
        var words = Enumerable.Range(0, count).Select(_ => Pick(random)).ToArray();
        words[0] = char.ToUpperInvariant(words[0][0]) + words[0][1..];
        return string.Join(' ', words);
    }

    // A short post: one to three sentences, under the 500-character limit (ASCII, so characters are graphemes).
    public static string ShortPost(Random random, IReadOnlyList<string> mentions)
    {
        var text = new StringBuilder();
        var sentences = random.Next(1, 4);
        for (var i = 0; i < sentences; i++)
        {
            if (i > 0) text.Append(' ');
            text.Append(Sentence(random, 4, 16));
        }
        if (random.Next(8) == 0) text.Append(" #").Append(Pick(random));
        foreach (var handle in mentions) text.Insert(0, "@" + handle + " ");
        var body = text.ToString();
        return body.Length <= 480 ? body : body[..body.LastIndexOf(' ', 479)];
    }

    // An article body: a few Markdown paragraphs, sometimes with a heading.
    public static string Article(Random random, IReadOnlyList<string> mentions)
    {
        var text = new StringBuilder();
        if (random.Next(3) == 0) text.Append("## ").Append(Title(random)).Append("\n\n");
        var paragraphs = random.Next(3, 8);
        for (var p = 0; p < paragraphs; p++)
        {
            if (p > 0) text.Append("\n\n");
            var sentences = random.Next(2, 6);
            for (var s = 0; s < sentences; s++)
            {
                if (s > 0) text.Append(' ');
                text.Append(Sentence(random, 6, 18));
            }
        }
        if (mentions.Count > 0) text.Append("\n\nThanks to ").Append(string.Join(" and ", mentions.Select(h => "@" + h))).Append('.');
        return text.ToString();
    }

    // A slug as articles get one (lowercase ASCII words joined by '-'), made unique by a suffix.
    public static string Slug(string title, int suffix)
    {
        var words = title.ToLowerInvariant().Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var slug = string.Join('-', words);
        if (slug.Length > 60) slug = slug[..60].TrimEnd('-');
        return $"{slug}-{suffix}";
    }

    private static readonly string[] FirstNames =
        ["Ada", "Ben", "Cleo", "Dev", "Elena", "Farid", "Grace", "Hugo", "Iris", "Jon", "Kemi", "Lars", "Mina", "Noor", "Omar",
         "Priya", "Quinn", "Rosa", "Sami", "Tara", "Uma", "Vik", "Wren", "Xia", "Yusuf", "Zoe"];
    private static readonly string[] LastNames =
        ["Abara", "Berg", "Costa", "Diaz", "Eriksen", "Fischer", "Garcia", "Haddad", "Ito", "Jensen", "Kowalski", "Lind",
         "Moreau", "Nakamura", "Okafor", "Patel", "Quiroga", "Rossi", "Silva", "Tanaka", "Ueda", "Varga", "Weber", "Yilmaz"];

    public static string PersonName(Random random) => $"{FirstNames[random.Next(FirstNames.Length)]} {LastNames[random.Next(LastNames.Length)]}";
}
