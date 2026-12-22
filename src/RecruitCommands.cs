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

// How jailers handle a prisoner. Break: leaves them hungry, with just enough food to stay awake (Despair). WinOver: keeps them fed on the best
// food there is (Loyalty). Off: leaves them alone. Follow: a prisoner without a mode of their own, handled the way all the others are.
// The numbers are saved and shared with Work Manager, so they never change
public enum PrisonerMode : byte { Off = 0, WinOver = 1, Break = 2, Follow = 3 }

// Gives one of the player's characters the Jailer job or takes it away
public sealed record JailerCommand(CharacterId Who, bool On) : SimCommand, IPausedCommand;

// Sets how jailers handle one prisoner, or all of them (Prisoner is none)
public sealed record PrisonerModeCommand(CharacterId Prisoner, PrisonerMode Mode) : SimCommand, IPausedCommand;

// The player's yes (or no again) to a prisoner joining by themselves as soon as they're ready; at once when they already are
public sealed record ApproveCommand(CharacterId Prisoner, bool On) : SimCommand, IPausedCommand;

sealed class ApproveCodec : ICommandCodec<ApproveCommand>
{
    public void Write(BinaryWriter writer, ApproveCommand command)
    {
        Ids.Write(writer, command.Prisoner);
        writer.Write(command.On);
    }

    public ApproveCommand Read(BinaryReader reader, long tick) => new(Ids.Read(reader), reader.ReadBoolean()) { Tick = tick };
}

sealed class JailerCodec : ICommandCodec<JailerCommand>
{
    public void Write(BinaryWriter writer, JailerCommand command)
    {
        Ids.Write(writer, command.Who);
        writer.Write(command.On);
    }

    public JailerCommand Read(BinaryReader reader, long tick) => new(Ids.Read(reader), reader.ReadBoolean()) { Tick = tick };
}

sealed class PrisonerModeCodec : ICommandCodec<PrisonerModeCommand>
{
    public void Write(BinaryWriter writer, PrisonerModeCommand command)
    {
        Ids.Write(writer, command.Prisoner);
        writer.Write((byte)command.Mode);
    }

    public PrisonerModeCommand Read(BinaryReader reader, long tick)
    {
        var who = Ids.Read(reader);
        var mode = (PrisonerMode)reader.ReadByte();
        if (!Enum.IsDefined(mode)) throw new InvalidDataException("Unknown prisoner mode.");
        return new PrisonerModeCommand(who, mode) { Tick = tick };
    }
}
