namespace ClashManager.Models
{
    // What the results of a clash test are grouped by.
    public enum GroupingMode
    {
        // Nothing: the results stay outside groups. Only the second level of grouping can be None.
        None,
        // The level the clash lies on.
        Storey,
        // The crossing of grid axes and level that is the nearest to the clash.
        Location,
        // The element of the clash that belongs to architecture or structure.
        ClashElement,
        // The category of that element.
        ElementCategory,
        // The system of the MEP element of the clash.
        MepSystem,
        // The element from selection A of the clash test.
        ElementA,
        // The system for plumbing/HVAC, the element for architecture/structure, or the clash location.
        DisciplineA
    }
}
