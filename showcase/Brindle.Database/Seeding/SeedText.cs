/// <summary>
/// The words the seed draws from. Every name, firm and place is made up, and the identifiers are in
/// forms that are never issued (a QQ national insurance prefix, a GB00 account, the 01632 960 phone
/// range), so nothing here can be a real person's.
/// </summary>
static class SeedText
{
    public static readonly string[] FirstNames =
    [
        "Adele", "Barnaby", "Carys", "Desmond", "Elspeth", "Fintan", "Greta", "Hamish", "Imogen", "Jasper",
        "Kirsten", "Lorcan", "Maeve", "Nikhil", "Odette", "Percy", "Quentin", "Rosalind", "Silas", "Tamsin",
        "Ulrich", "Verity", "Wilfred", "Xanthe", "Yusuf", "Zelda", "Anselm", "Beatrix", "Cormac", "Dilys",
        "Ewan", "Farah", "Gideon", "Henrietta", "Idris", "Jocelyn", "Kofi", "Lavinia", "Mungo", "Nerys"
    ];

    public static readonly string[] Surnames =
    [
        "Ashdown", "Birtwhistle", "Calloway", "Dunmore", "Eastlake", "Fairweather", "Gillespie", "Hawthorne",
        "Inglewood", "Jephson", "Kettlewell", "Lockhart", "Merriweather", "Northcott", "Oakenshaw", "Pemberton",
        "Quarrington", "Ravenscroft", "Stanhope", "Thackeray", "Underhill", "Vanstone", "Winterbourne", "Yardley",
        "Abernathy", "Blackwood", "Copperfield", "Drummond", "Easterby", "Fennimore", "Greenhalgh", "Holloway",
        "Ironside", "Jessop", "Kingsnorth", "Loxley", "Mossop", "Nethercott", "Ormerod", "Pargeter"
    ];

    public static readonly string[] Streets =
    [
        "Mill Lane", "Church Street", "Orchard Close", "Station Road", "The Crescent", "Tanner's Row",
        "Larch Avenue", "Quarry Bank", "Foundry Street", "Heron Way", "Old Forge Lane", "Bellfield Road",
        "Weaver's Yard", "Kiln Lane", "Saltmarsh Drive", "Copse Hill"
    ];

    // One row per region, in the order the regions are seeded.
    public static readonly string[][] Towns =
    [
        ["Thornwick", "Kelbridge", "Dunmere", "Brackley Moor"],
        ["Ashcombe", "Stanbrook", "Hollowell", "Marlow Fen"],
        ["Wexcombe", "Oakhaven", "Fernleigh", "Eastmere"],
        ["Penhallow", "Tideford", "Combe Regis", "Larkhaven"]
    ];

    public static readonly string[] Insurers =
    [
        "Halcyon Mutual", "Northgate Assurance", "Kestrel General", "Pennine & Coastal", "Aldergrove Insurance"
    ];

    public static readonly string[] Relationships = ["Spouse", "Tenant", "Named driver", "Executor", "Adult child"];

    public static readonly string[] Statements =
    [
        "Saw the other vehicle pull out without looking.",
        "Heard the crash from the garden and came round to help.",
        "Was walking past when the tree came down across the fence.",
        "Noticed water coming through the ceiling of the flat below.",
        "Saw two people leaving by the side gate at about four in the morning."
    ];

    public static readonly string[] Notes =
    [
        "Called the policyholder; confirmed loss date and circumstances.",
        "Photos received and added to the file.",
        "Requested two quotes from panel suppliers.",
        "Loss adjuster visit booked.",
        "Excess explained; customer content to proceed.",
        "Quote reviewed, within the expected range.",
        "Reserve set after first assessment.",
        "Awaiting the police crime reference number.",
        "Supplier confirmed a start date with the customer.",
        "Chased the customer for proof of ownership."
    ];

    public static readonly string[] PrivilegedNotes =
    [
        "Counsel advises liability is likely to be shared; do not admit fault in correspondence.",
        "Legal: recovery against the third party's insurer is viable. Issue a letter before claim.",
        "Counsel's view is that the exclusion applies to the outbuilding only."
    ];

    public static LossType[] LossTypes(string cover) =>
        cover switch
        {
            "HOME" => [LossType.Storm, LossType.Storm, LossType.Water, LossType.Fire, LossType.Theft],
            "CONT" => [LossType.Theft, LossType.Theft, LossType.Water, LossType.Fire],
            "MOTR" => [LossType.Collision, LossType.Collision, LossType.Collision, LossType.Theft],
            "LAND" => [LossType.Water, LossType.Storm, LossType.Fire, LossType.Liability],
            _ => [LossType.Theft, LossType.Liability]
        };

    public static string[] Summaries(LossType loss) =>
        loss switch
        {
            LossType.Storm =>
            [
                "Roof tiles lifted in overnight gale",
                "Fence and shed destroyed by fallen tree",
                "Chimney stack damaged by high wind",
                "Ground floor flooded after the river burst its banks",
                "Hail damage to conservatory roof"
            ],
            LossType.Fire =>
            [
                "Kitchen fire from chip pan",
                "Electrical fire in garage",
                "Smoke damage throughout first floor",
                "Chimney fire spread to the loft"
            ],
            LossType.Theft =>
            [
                "Break-in through rear patio door",
                "Bicycles taken from locked shed",
                "Jewellery and laptop stolen while away",
                "Vehicle stolen from driveway overnight",
                "Tools taken from van"
            ],
            LossType.Collision =>
            [
                "Rear-ended at traffic lights",
                "Side-swiped while parked",
                "Collision at roundabout, both drivers dispute fault",
                "Reversed into bollard in car park",
                "Hit a deer on a country road"
            ],
            LossType.Water =>
            [
                "Burst pipe in loft flooded two bedrooms",
                "Washing machine hose failed",
                "Leak under bath brought down kitchen ceiling",
                "Frozen pipe split in outhouse"
            ],
            _ =>
            [
                "Visitor slipped on icy front path",
                "Falling slate damaged neighbour's car",
                "Tenant injured by loose stair rail",
                "Dog bit a delivery driver"
            ]
        };

    public static string[] Scopes(LossType loss) =>
        loss switch
        {
            LossType.Storm =>
            [
                "Strip and re-tile rear roof slope",
                "Replace ridge tiles and repoint chimney",
                "Remove fallen tree and rebuild fence"
            ],
            LossType.Fire =>
            [
                "Strip out and refit kitchen",
                "Smoke clean and redecorate first floor",
                "Rewire garage and replace consumer unit"
            ],
            LossType.Theft =>
            [
                "Replace patio door and locks",
                "Board up and reglaze rear window"
            ],
            LossType.Collision =>
            [
                "Replace rear bumper and tailgate",
                "Repair and respray nearside doors",
                "Replace front wing and headlamp"
            ],
            _ =>
            [
                "Dry out and replaster ceiling",
                "Replace flooring in two bedrooms",
                "Trace and repair leak, then make good"
            ]
        };

    // The trades of the firms in Seeder, by the work a loss of that kind leaves behind.
    public static string[] Trades(LossType loss) =>
        loss switch
        {
            LossType.Storm => ["Roofing", "Building"],
            LossType.Fire => ["Restoration", "Electrical", "Building"],
            LossType.Theft => ["Glazing", "Building"],
            LossType.Collision => ["Motor repair"],
            _ => ["Plumbing", "Restoration", "Building"]
        };
}
