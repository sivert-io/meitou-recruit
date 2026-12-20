using Meitou.Simulation;
using Meitou.Simulation.Network;

namespace Recruit;

// Pay Price cats and the NPC joins the talker's squad (or another of the player's squads with room)
public sealed record HireCommand(CharacterId Npc, CharacterId Talker, long Price) : SimCommand;

// The feeder hands one food item from its own inventory to the caged prisoner
public sealed record FeedCommand(CharacterId Feeder, CharacterId Prisoner) : SimCommand;

// A prisoner at full loyalty is let out of the cage and joins the talker's squad
// Broken: the starved path (despair at 100) instead of the loyalty path
public sealed record InviteCommand(CharacterId Prisoner, CharacterId Talker, bool Broken = false) : SimCommand;

static class Ids
{
    public static void Write(BinaryWriter writer, CharacterId id)
    {
        writer.Write(id.Slot);
        writer.Write(id.Generation);
    }

    public static CharacterId Read(BinaryReader reader) => new(reader.ReadInt32(), reader.ReadInt32());
}

sealed class HireCodec : ICommandCodec<HireCommand>
{
    public void Write(BinaryWriter writer, HireCommand command)
    {
        Ids.Write(writer, command.Npc);
        Ids.Write(writer, command.Talker);
        writer.Write(command.Price);
    }

    public HireCommand Read(BinaryReader reader, long tick)
    {
        var npc = Ids.Read(reader);
        var talker = Ids.Read(reader);
        long price = reader.ReadInt64();
        if (price < 0) throw new InvalidDataException("A hire's price is not negative.");
        return new HireCommand(npc, talker, price) { Tick = tick };
    }
}

sealed class FeedCodec : ICommandCodec<FeedCommand>
{
    public void Write(BinaryWriter writer, FeedCommand command)
    {
        Ids.Write(writer, command.Feeder);
        Ids.Write(writer, command.Prisoner);
    }

    public FeedCommand Read(BinaryReader reader, long tick) => new(Ids.Read(reader), Ids.Read(reader)) { Tick = tick };
}

sealed class InviteCodec : ICommandCodec<InviteCommand>
{
    public void Write(BinaryWriter writer, InviteCommand command)
    {
        Ids.Write(writer, command.Prisoner);
        Ids.Write(writer, command.Talker);
        writer.Write(command.Broken);
    }

    public InviteCommand Read(BinaryReader reader, long tick) => new(Ids.Read(reader), Ids.Read(reader), reader.ReadBoolean()) { Tick = tick };
}

// Turns the Jailer job on or off for one of the player's characters: a jailer feeds and treats the prisoners in the player's cages by itself
public sealed record JailerCommand(CharacterId Who, bool On) : SimCommand;

// Tells jailers to leave a prisoner unfed (the starve-to-break path) or to feed them again
public sealed record StarveCommand(CharacterId Prisoner, bool On) : SimCommand;

sealed class JailerCodec : ICommandCodec<JailerCommand>
{
    public void Write(BinaryWriter writer, JailerCommand command)
    {
        Ids.Write(writer, command.Who);
        writer.Write(command.On);
    }

    public JailerCommand Read(BinaryReader reader, long tick) => new(Ids.Read(reader), reader.ReadBoolean()) { Tick = tick };
}

sealed class StarveCodec : ICommandCodec<StarveCommand>
{
    public void Write(BinaryWriter writer, StarveCommand command)
    {
        Ids.Write(writer, command.Prisoner);
        writer.Write(command.On);
    }

    public StarveCommand Read(BinaryReader reader, long tick) => new(Ids.Read(reader), reader.ReadBoolean()) { Tick = tick };
}
