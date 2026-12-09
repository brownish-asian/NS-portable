using navigationshurely.normalmodels;

namespace navigationshurely.normalinput 
{
  public class Command 
  {
    public State Mode { get; set; }
    public int Quantity { get; set; }
    public Direct Direction { get; set; }
    public string? SearchText { get; set; }
  }
}
