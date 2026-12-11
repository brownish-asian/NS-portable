using System;
using System.Linq;
using System.Collections.Generic;
using navigationshurely.normalinput;
using navigationshurely.data;
using navigationshurely.ViewModels;
using CommunityToolkit.Mvvm.ComponentModel;

namespace navigationshurely.list
{
  public partial class Manager : ViewModelBase
  {
    private readonly Linguist _linguist;
    private readonly Navigator __navigator;
    private RightListRequest _currentRequest;

    public event Action? ListChanged;
    private List<BookNameEntry> linguistsBookList;
    private List<QuantifierEntry> linguistsQuantiferList;

    private List<Verse> searchResults;

    [ObservableProperty]
    private ObservableCollection<object> _items;

    [ObservableProperty]
    private bool _visibility = true;

    public Manager(Linguist linguist, Navigator navigator)
    {
      _linguist = linguist;
      _navigator = navigator;

      linguistsBookList = _linguist.LinguistBookAliases.Select(kvp => new BookNameEntry {BookAlias = kvp.Key, ProperBookName = Verse.GetBookTitle(kvp.Value, BibleDatabase.Master().GetTranslationNumber())}).ToList();
      linguistsQuantifierList = _linguist.LinguistQuantifiers.Select(kvp => new QuantifierEntry { Char = kvp.Key, Quantity = kvp.Value, IsFastQuantifier = false });

      searchResults = _navigator.somethinglol;

      _linguist.ListRequestChanged += UpdateList;
      _navigator.ListRequestChanged += UpdateList;
    }

    private void UpdateList()
    {
      RightListRequest navigatorsSay = _navigator.Options;
      if (navigatorsSay.Kind == RightListKind.Hidden)
      {
        Visibility = false;
        return;
      }

      RightListRequest linguistsSay = _linguist.Options;
      //i was writing this before i realised that navigator is filtering their own list :(
      //now that i'm working with avalonia, i have no idea which solution is supposed to be the better one, the one where navigator is the one deciding
      //to filter, or if this manager class should be the one deciding how to filter. 
      //
      //also, linguist does a lot of the filtering lmao
      if (linguistsSay.SearchRefinementText == null)
      {
        switch (linguistsSay.Kind)
        {
          case RightListKind.BookAliases:
            _items = linguistsBookList;
            break;
          case RightListKind.QuantifierAliases:
            _items = linguistsQuantifierList;
            break;
          case RightListKind.SearchResults:
            _items = ;
            break;
        }
      }
    }
  }
}
