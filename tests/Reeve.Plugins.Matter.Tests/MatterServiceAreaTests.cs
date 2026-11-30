using AwesomeAssertions;
using Reeve.Plugins.Matter;
using Xunit;

namespace Reeve.Plugins.Matter.Tests;

public sealed class MatterServiceAreaTests
{
    private static string Areas(params string[] entries) => $"{{\"0\":[{string.Join(",", entries)}]}}";

    private static string Named(int id, string name) =>
        $"{{\"0\":{id},\"1\":null,\"2\":{{\"0\":{{\"0\":\"{name}\",\"1\":null,\"2\":null}},\"1\":null}}}}";

    private static string Nameless(int id) =>
        $"{{\"0\":{id},\"1\":null,\"2\":{{\"0\":null,\"1\":null}}}}";

    [Fact]
    public void A_room_named_twice_in_one_request_is_still_that_one_room()
    {
        var map = MatterServiceAreas.Read(Areas(Named(1, "Kitchen"), Named(2, "Lounge")));

        map.IdsFor(["Kitchen", "Kitchen"]).Should().Equal(1u);
    }

    [Fact]
    public void A_status_the_spec_has_not_defined_yet_is_described_rather_than_thrown_over()
    {
        MatterServiceAreas.ReadSelectAreasFailure("{\"0\":4}").Should().NotBeNullOrEmpty();
        MatterServiceAreas.ReadSelectAreasFailure("{\"0\":200}").Should().NotBeNullOrEmpty();
    }

    [Fact]
    public void A_nameless_entry_does_not_rob_the_room_of_a_name_listed_beside_it()
    {
        MatterServiceAreas.Read(Areas(Nameless(5), Named(5, "Kitchen"))).Tokens.Should().Equal("Kitchen");
    }

    [Fact]
    public void Each_named_area_becomes_a_token_carrying_its_own_name()
    {
        var map = MatterServiceAreas.Read(Areas(Named(1, "Kitchen"), Named(2, "Lounge")));

        map.Tokens.Should().Equal("Kitchen", "Lounge");
        map.IdFor("Kitchen").Should().Be(1);
        map.IdFor("Lounge").Should().Be(2);
    }

    [Fact]
    public void An_area_with_no_name_still_gets_a_token()
    {
        var map = MatterServiceAreas.Read(Areas(Named(1, "Kitchen"), Nameless(9)));

        map.Tokens.Should().Equal("Kitchen", "Area 9");
        map.IdFor("Area 9").Should().Be(9);
    }

    [Fact]
    public void Two_areas_sharing_a_name_are_told_apart_by_their_id_and_neither_keeps_the_bare_name()
    {
        var map = MatterServiceAreas.Read(Areas(Named(4, "Bedroom"), Named(2, "Kitchen"), Named(7, "Bedroom")));

        map.Tokens.Should().Equal("Bedroom (4)", "Kitchen", "Bedroom (7)");
        map.IdFor("Bedroom (4)").Should().Be(4);
        map.IdFor("Bedroom (7)").Should().Be(7);
        map.IdFor("Bedroom").Should().BeNull();
    }

    [Fact]
    public void Deleting_one_of_two_rooms_that_shared_a_name_never_re_points_the_other_ones_token()
    {
        var before = MatterServiceAreas.Read(Areas(Named(4, "Bedroom"), Named(7, "Bedroom")));
        var after = MatterServiceAreas.Read(Areas(Named(7, "Bedroom")));

        before.IdFor("Bedroom (4)").Should().Be(4);
        before.IdFor("Bedroom (7)").Should().Be(7);
        after.IdFor("Bedroom (4)").Should().BeNull();
        after.IdFor("Bedroom (7)").Should().BeNull();
        after.IdFor("Bedroom").Should().Be(7);
    }

    [Fact]
    public void A_name_that_already_looks_disambiguated_does_not_collide_with_a_generated_suffix()
    {
        var map = MatterServiceAreas.Read(
            Areas(Named(4, "Bedroom"), Named(7, "Bedroom"), Named(9, "Bedroom (4)")));

        map.Tokens.Should().OnlyHaveUniqueItems();
        map.Tokens.Select(map.IdFor).Should().Equal(4u, 7u, 9u);
    }

    [Fact]
    public void The_ids_a_command_carries_come_back_in_the_order_the_device_lists_them()
    {
        var map = MatterServiceAreas.Read(Areas(Named(1, "Kitchen"), Named(2, "Lounge"), Named(3, "Balcony")));

        map.IdsFor(["Balcony", "Kitchen"]).Should().Equal(1, 3);
    }

    [Fact]
    public void A_request_naming_even_ONE_room_the_device_no_longer_offers_is_refused_whole()
    {
        var map = MatterServiceAreas.Read(Areas(Named(1, "Kitchen")));

        map.IdsFor(["Kitchen", "Attic"]).Should().BeNull();
    }

    [Fact]
    public void A_request_naming_only_renamed_rooms_is_refused_rather_than_sent_as_an_empty_list()
    {
        var map = MatterServiceAreas.Read(Areas(Named(1, "Kitchen")));

        map.IdsFor(["Attic", "Cellar"]).Should().BeNull();
    }

    [Fact]
    public void An_explicitly_empty_request_is_sent_as_an_empty_list_because_that_is_the_whole_home()
    {
        var map = MatterServiceAreas.Read(Areas(Named(1, "Kitchen")));

        map.IdsFor([]).Should().BeEmpty();
    }

    [Fact]
    public void A_reported_empty_selection_stays_empty_because_that_is_the_whole_home()
    {
        var map = MatterServiceAreas.Read(Areas(Named(1, "Kitchen")));

        map.TokensFor([]).Should().BeEmpty();
    }

    [Fact]
    public void A_selection_naming_only_rooms_the_device_no_longer_lists_reads_as_unknown_not_as_whole_home()
    {
        var map = MatterServiceAreas.Read(Areas(Named(1, "Kitchen")));

        map.TokensFor([98, 99]).Should().BeNull();
    }

    [Fact]
    public void A_selection_is_named_in_the_order_the_device_lists_its_areas()
    {
        var map = MatterServiceAreas.Read(Areas(Named(1, "Kitchen"), Named(2, "Lounge"), Named(3, "Balcony")));

        map.TokensFor([3, 1]).Should().Equal("Kitchen", "Balcony");
    }

    [Fact]
    public void A_selection_whose_entries_do_not_parse_is_unreadable_rather_than_the_whole_home()
    {
        MatterServiceAreas.ReadSelectedAreaIds("{\"2\":[null,null]}").Should().BeNull();
        MatterServiceAreas.ReadSelectedAreaIds("{\"2\":[4,\"seven\"]}").Should().BeNull();
        MatterServiceAreas.ReadSelectedAreaIds("{\"2\":[4,-1]}").Should().BeNull();
    }

    [Fact]
    public void The_SAME_room_reported_twice_collapses_rather_than_becoming_unselectable()
    {
        var map = MatterServiceAreas.Read(Areas(Named(5, "Kitchen"), Named(5, "Kitchen")));

        map.Tokens.Should().Equal("Kitchen");
        map.IdsFor(map.Tokens).Should().Equal(5u);
    }

    [Fact]
    public void A_name_chain_the_fixed_point_cannot_settle_still_leaves_every_room_addressable()
    {
        var map = MatterServiceAreas.Read(Areas(
            Named(1, "S"), Named(2, "S"), Named(3, "S (1)"), Named(4, "S (1) (3)"), Named(5, "S (1) (3) (4)")));

        map.Tokens.Should().OnlyHaveUniqueItems();
        map.Tokens.Select(map.IdFor).Should().Equal(1u, 2u, 3u, 4u, 5u);
    }

    [Fact]
    public void A_room_name_carrying_a_control_character_is_cleaned_rather_than_advertised_unusable()
    {
        var map = MatterServiceAreas.Read(Areas(Named(1, "Kitchen\\nlower")));

        map.Tokens.Should().Equal("Kitchen lower");
    }

    [Fact]
    public void A_report_keeps_the_rooms_it_can_name_and_says_nothing_about_the_ones_it_cannot()
    {
        var map = MatterServiceAreas.Read(Areas(Named(1, "Kitchen"), Named(2, "Lounge")));

        map.TokensFor([99, 2]).Should().Equal("Lounge");
        map.TokenFor(99).Should().BeNull();
    }

    [Fact]
    public void Selected_areas_are_read_as_ids_and_an_absent_attribute_is_not_an_empty_selection()
    {
        MatterServiceAreas.ReadSelectedAreaIds("{\"0\":[],\"2\":[4,7]}").Should().Equal(4u, 7u);
        MatterServiceAreas.ReadSelectedAreaIds("{\"2\":[]}").Should().BeEmpty();
        MatterServiceAreas.ReadSelectedAreaIds("{\"0\":[]}").Should().BeNull();
        MatterServiceAreas.ReadSelectedAreaIds("{\"2\":null}").Should().BeNull();
        MatterServiceAreas.ReadSelectedAreaIds(null).Should().BeNull();
    }

    [Fact]
    public void The_current_area_is_a_single_nullable_id()
    {
        MatterServiceAreas.ReadCurrentAreaId("{\"3\":7}").Should().Be(7u);
        MatterServiceAreas.ReadCurrentAreaId("{\"3\":null}").Should().BeNull();
        MatterServiceAreas.ReadCurrentAreaId("{}").Should().BeNull();
    }

    [Fact]
    public void A_robot_refusing_the_rooms_is_a_failure_even_though_the_invoke_itself_succeeded()
    {
        MatterServiceAreas.ReadSelectAreasFailure("{\"0\":0}").Should().BeNull();
        MatterServiceAreas.ReadSelectAreasFailure("{\"0\":1,\"1\":\"no such room\"}")
            .Should().Be("UnsupportedArea: no such room");
        MatterServiceAreas.ReadSelectAreasFailure("{\"0\":2}").Should().Be("InvalidInMode");
        MatterServiceAreas.ReadSelectAreasFailure("{\"0\":9}").Should().Be("status 9");
    }

    [Fact]
    public void A_robot_that_answers_nothing_readable_is_taken_at_its_word()
    {
        MatterServiceAreas.ReadSelectAreasFailure(null).Should().BeNull();
        MatterServiceAreas.ReadSelectAreasFailure("{}").Should().BeNull();
        MatterServiceAreas.ReadSelectAreasFailure("not json").Should().BeNull();
    }

    [Fact]
    public void A_chain_of_names_crafted_to_collide_still_leaves_one_token_per_room()
    {
        var map = MatterServiceAreas.Read(Areas(
            Named(1, "S"), Named(2, "S"), Named(3, "S (1)"), Named(4, "S (1) (3)"),
            Named(5, "S (1) (1)"), Named(6, "Area 6")));

        map.Tokens.Should().OnlyHaveUniqueItems();
        map.Tokens.Select(map.IdFor).Should().Equal(1u, 2u, 3u, 4u, 5u, 6u);
        map.IdsFor(map.Tokens).Should().NotBeNull("the picker must be able to send back every token it offers");
    }

    [Fact]
    public void A_multi_room_set_the_robot_rejects_names_the_status_it_gave()
    {
        MatterServiceAreas.ReadSelectAreasFailure("{\"0\":3}").Should().Be("InvalidSet");
    }

    [Fact]
    public void Everything_a_report_names_can_be_sent_straight_back_as_a_command()
    {
        var map = MatterServiceAreas.Read(Areas(Named(1, "Kitchen"), Named(2, "Lounge")));

        foreach (var reported in new[] { new uint[] { 1 }, [1, 2], [1, 99], [98, 99] })
        {
            if (map.TokensFor(reported) is not { } named) continue;
            map.IdsFor(named).Should().NotBeNull($"the UI sends back what was reported: [{string.Join(",", named)}]");
        }
    }

    [Fact]
    public void One_area_id_is_one_token_however_many_names_the_device_gives_it()
    {
        var map = MatterServiceAreas.Read(Areas(Named(5, "Kitchen"), Named(5, "Lounge")));

        map.Tokens.Should().HaveCount(1);
        map.TokensFor([5]).Should().Equal(map.Tokens);
        map.TokenFor(5).Should().Be(map.Tokens[0]);
    }

    [Fact]
    public void A_request_naming_an_unoffered_room_is_refused_even_when_another_token_repeats()
    {
        var map = MatterServiceAreas.Read(Areas(Named(1, "Kitchen"), Named(2, "Lounge")));

        map.IdsFor(["Kitchen", "Kitchen", "Attic"]).Should().BeNull();
    }

    [Fact]
    public void The_last_resort_token_is_keyed_by_id_and_never_lands_on_a_name_already_taken()
    {
        var map = MatterServiceAreas.Read(Areas(
            Named(1, "S"), Named(2, "S"), Named(3, "S (1)"), Named(4, "S (1) (3)"),
            Named(5, "S (1) (3) (4)"), Named(9, "Area 4")));

        map.Tokens.Should().OnlyHaveUniqueItems();
        map.Tokens.Select(map.IdFor).Should().Equal(1u, 2u, 3u, 4u, 5u, 9u);
        map.IdsFor(map.Tokens).Should().Equal(1u, 2u, 3u, 4u, 5u, 9u);
    }

    [Fact]
    public void A_malformed_or_absent_list_yields_no_areas_rather_than_throwing()
    {
        MatterServiceAreas.Read(null).Tokens.Should().BeEmpty();
        MatterServiceAreas.Read("{").Tokens.Should().BeEmpty();
        MatterServiceAreas.Read("{\"0\":\"not a list\"}").Tokens.Should().BeEmpty();
    }
}
