using System.Windows;

namespace FbAutoPoster
{
    public partial class AddItemDialog : Window
    {
        public string ItemName => TxtName.Text.Trim();
        public string ItemUrl => TxtUrl.Text.Trim();

        public AddItemDialog(string title, string nameLabel, string urlLabel, string defaultUrl = "")
        {
            InitializeComponent();
            Title = title;
            LblName.Text = nameLabel;
            LblUrl.Text = urlLabel;
            TxtUrl.Text = defaultUrl;
            Loaded += (_, _) => TxtName.Focus();
        }

        private void BtnOk_Click(object sender, RoutedEventArgs e)
        {
            if (string.IsNullOrWhiteSpace(ItemName))
            {
                MessageBox.Show("Vui lòng nhập tên.", "Thiếu thông tin", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }
            DialogResult = true;
        }
    }
}
