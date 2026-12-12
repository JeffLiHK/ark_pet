using System;
using System.Collections.Generic;
using System.Linq;

namespace ArkPet.Windows.Desktop;

internal sealed class RaceRoster<TPet> where TPet : notnull
{
    private readonly Dictionary<TPet, Choice> _choices = [];

    // A hidden or airborne pet can return. Only removal ends its participation for good.
    internal Choice[] Refresh(TPet[] pets, Func<TPet, string?> eligibleName)
    {
        foreach (TPet removed in _choices.Keys.Except(pets).ToArray())
        {
            _choices.Remove(removed);
        }

        var eligible = new List<Choice>();
        foreach (TPet pet in pets)
        {
            if (eligibleName(pet) is not { } name)
            {
                continue;
            }
            if (!_choices.TryGetValue(pet, out Choice? row) || row.Name != name)
            {
                row = row is null ? new Choice(pet, name) : row with { Name = name };
                _choices[pet] = row;
            }
            eligible.Add(row);
        }
        return [.. eligible];
    }

    internal sealed record Choice(TPet Pet, string Name)
    {
        public bool Selected { get; set; } = true;
        public string Label { get; set; } = string.Empty;
    }
}
