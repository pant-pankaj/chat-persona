# Free server on Oracle Cloud

Oracle's Always Free tier includes Arm (Ampere A1) compute with up to 4 cores and 24 GB of memory, and 200 GB of block storage. That is enough for the API, the database and a 3B to 7B model running on CPU.

You create the account yourself: it needs your card (a small temporary hold) and your own password.

## 1. Create the account

1. Sign up at https://www.oracle.com/cloud/free/
2. **Choose the home region carefully: it cannot be changed later.** For India, Mumbai or Hyderabad keeps the server close to your users.
3. Free Arm machines sometimes show "Out of capacity". If that happens, try again later, or try a different availability domain in the same region.

## 2. Create the machine

In the console: **Compute → Instances → Create instance**

| Setting | Value |
| --- | --- |
| Image | Ubuntu 24.04 (the aarch64 / Arm build) |
| Shape | VM.Standard.A1.Flex, 4 OCPU, 24 GB memory |
| Boot volume | 100 GB (keeps room inside the 200 GB free limit) |
| SSH key | Upload your public key (`ssh-keygen -t ed25519` if you don't have one) |

Check that the **Always Free-eligible** label shows before you click Create.

## 3. Open the web port

Oracle blocks ports in two places. Open 443 in both:

1. **Networking → Virtual cloud networks → your VCN → Security lists → Default:** add an ingress rule for TCP port 443 from `0.0.0.0/0`.
2. On the machine itself:

```bash
sudo iptables -I INPUT 6 -m state --state NEW -p tcp --dport 443 -j ACCEPT
sudo netfilter-persistent save
```

## 4. Install what the server needs

```bash
sudo apt update && sudo apt upgrade -y
sudo apt install -y dotnet-sdk-8.0 git build-essential cmake

# llama.cpp, built for this CPU (runs the model)
git clone https://github.com/ggml-org/llama.cpp
cd llama.cpp && cmake -B build && cmake --build build --config Release -j 4
```

## 5. First model test (the week 1 check)

Download a small GGUF model from Hugging Face (start with Qwen 2.5 3B Instruct, Q4_K_M), then:

```bash
./build/bin/llama-cli -m qwen2.5-3b-instruct-q4_k_m.gguf -t 4 \
  -p "Reply in Hinglish like a close friend: hey kya kar rahi hai"
```

Note the tokens-per-second figure it prints. Then try the 7B model and compare. Pick the largest model that still replies at a speed that feels like chatting.

## 6. Keep it free

- Stay within 4 OCPU, 24 GB memory and 200 GB storage in total across all machines.
- Oracle may reclaim Always Free machines that sit idle for a long time. A server that answers chats regularly will not be idle.
