namespace MainServer.Services;

public interface ITokenCipher
{
    string Encrypt(string plaintext);
    string Decrypt(string stored);
}
